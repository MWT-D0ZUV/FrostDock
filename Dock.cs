using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using static System.IO.Path;

public sealed class DockRow {
    public string Id="", Name="", Current="", Latest="", Pending="";
    public bool Pinned, Changed, CanRestore, Waiting, IsBackup, Damaged;
    public string Fingerprint="", ScanResult="", Declared="", Seen="";
    public bool Removed, Conflict;
    public bool Review=>!Removed && Pending=="" && (Damaged || (!Pinned && !Waiting && Latest!="" && (Changed || Current=="")));
}

public static class Dock {
    const string CDS="3852119498";
    sealed class Operation {
        public string Action {get;set;}
        public string Stamp {get;set;}
    }
    sealed class Settings {
        public string Root {get;set;}="";
        public string Legacy {get;set;}="";
        public Dictionary<string,string> Backup {get;set;}=new();
        public Dictionary<string,string> Snapshot {get;set;}=new();
        public HashSet<string> Removed {get;set;}=new();
        public string Next {get;set;}="";
        public bool Ask {get;set;}=true;
        public HashSet<string> Pins {get;set;}=new();
        public Dictionary<string,Operation> Queue {get;set;}=new();
        public Dictionary<string,string> Versions {get;set;}=new();
        public Dictionary<string,string> Stamps {get;set;}=new();
        public Dictionary<string,string> KeptLocal {get;set;}=new();
        public HashSet<string> Blocked {get;set;}=new();
        public HashSet<string> BadBackup {get;set;}=new();
    }
    static readonly object Gate=new();
    static Settings cfg;
    static string file, workshop, steam, cache, game;
    static FileStream session, editor;
    public static string Root=>cfg.Root;
    public static string NextRoot=>cfg.Next;
    public static string DefaultRoot=>Combine(workshop,"FrostDock","602960");
    public static string Status {get;private set;}="";
    internal static string Active=>steam;
    static string Vault=>Combine(Root,"Vault");
    static string History=>Combine(Root,"History");
    static string NewId()=>DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff")+"-"+Guid.NewGuid().ToString("N");
    static void Check(bool ok,string reason) { if(!ok) throw new InvalidOperationException(reason); }
    static bool Numeric(string id)=>id!=null && Regex.IsMatch(id,@"\A[1-9][0-9]{0,19}\z") && ulong.TryParse(id,out _);
    static void Valid(string id)=>Check(Numeric(id)&&id!=CDS,"不支持这个工坊编号");
    static void Plain(string p)=>Check((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"跳过链接目录或文件 "+p);
    static void Parents(string p) {
        for(var d=new DirectoryInfo(p);d!=null;d=d.Parent) {
            try { Plain(d.FullName); } catch(DirectoryNotFoundException) {} catch(FileNotFoundException) {}
        }
    }
    static bool Under(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(TrimEndingDirectorySeparator(b)+DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static string Destination(string path) {
        Check(IsPathFullyQualified(path)&&Regex.IsMatch(path,@"^[a-zA-Z]:[\\/]"),"请填写本机完整目录，如 E:\\我的冻结区");
        string p=TrimEndingDirectorySeparator(GetFullPath(path));
        Check(p.Length>3 && !p.Substring(2).Contains(':') && !p.Split(DirectorySeparatorChar).Any(n=>n.EndsWith('.')||n.EndsWith(' ')),"目录名称无效");
        foreach(var blocked in new[]{Combine(workshop,"content"),Combine(workshop,"downloads"),Combine(workshop,"temp"),game,GetDirectoryName(GetDirectoryName(cache))})
            Check(!Under(p,blocked)&&!Under(blocked,p),"请避开游戏目录、用户数据和 Steam 下载目录");
        Parents(p);
        return p;
    }
    static void Save() {
        var temp=file+"."+NewId();
        File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(cfg,new JsonSerializerOptions{WriteIndented=true}));
        File.Move(temp,file,true);
    }
    static void Edit(Action change) {
        lock(Gate) {
            Check(editor!=null,"请在客户端管理");
            var before=JsonSerializer.SerializeToUtf8Bytes(cfg);
            try { change(); Save(); } catch { cfg=JsonSerializer.Deserialize<Settings>(before); throw; }
        }
    }
    public static bool AskCleanup { get=>cfg.Ask; set=>Edit(()=>cfg.Ask=value); }
    static void EmptyTarget(string p) {
        Check(!Under(p,Root)&&!Under(Root,p),"新旧目录不能互相包含");
        Check(!File.Exists(p)&&(!Directory.Exists(p)||!Directory.EnumerateFileSystemEntries(p).Any()),"为保留原有文件，请选一个空目录");
    }
    public static void SetRoot(string absolutePath)=>Edit(()=>{
        var p=Destination(absolutePath.Trim());
        if(p.Equals(Root,StringComparison.OrdinalIgnoreCase)) { cfg.Next=""; return; }
        EmptyTarget(p); cfg.Next=p;
    });
    static void Relocate() {
        string p=Destination(cfg.Next); EmptyTarget(p);
        Directory.CreateDirectory(p);
        foreach(var sub in new[]{"Vault","History"}) {
            string from=Combine(Root,sub);
            if(Directory.Exists(from)) Copy(from,Combine(p,sub));
        }
        Edit(()=>{cfg.Root=p;cfg.Next="";});
        Status="已切换目录，旧目录保留为备份。";
    }
    internal static void Open(string home,string gameDir,string oldCache,bool client) {
        game=GetFullPath(gameDir);
        workshop=GetFullPath(Combine(game,"..","..","workshop"));
        steam=Combine(workshop,"content","602960"); cache=GetFullPath(oldCache);
        file=Combine(home,"settings.json");
        if(client) editor=File.Open(Combine(home,"client.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        cfg=File.Exists(file)?JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(file)):new Settings{Root=DefaultRoot};
        cfg.Root=Destination(cfg.Root);
        var lease=Combine(home,"active.lock");
        if(client) {
            using var exclusive=File.Open(lease,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            if(!File.Exists(file)) Save();
            Parents(Vault); Parents(History);
            if(cfg.Next!="") {
                try { Relocate(); }
                catch(Exception ex) { Edit(()=>cfg.Next=""); Status="目录未切换，继续使用旧目录。"+ex.Message; }
            }
            foreach(var pair in cfg.Queue.ToArray()) Apply(pair.Key,pair.Value);
        }
        session=File.Open(lease,FileMode.OpenOrCreate,FileAccess.Read,FileShare.Read);
        Parents(steam); Check(Directory.Exists(steam),"找不到 Steam 工坊目录");
        SelectPackages();
    }
    static IEnumerable<string> Ids(string path) {
        if(!Directory.Exists(path)) yield break;
        Parents(path);
        foreach(var p in Directory.EnumerateDirectories(path)) {
            var id=GetFileName(p); if(!Numeric(id)) continue;
            Plain(p); yield return id;
        }
    }
    static IEnumerable<string> Files(string dir) {
        Plain(dir);
        foreach(string p in Directory.EnumerateFileSystemEntries(dir)) {
            Plain(p);
            Check(!GetFileName(p).Equals(".copying",StringComparison.OrdinalIgnoreCase),"安装尚未完成 "+dir);
            if(Directory.Exists(p)) { foreach(var f in Files(p)) yield return f; }
            else yield return p;
        }
    }
    static void Copy(string src,string dst) {
        Parents(src); Parents(dst); Check(!Directory.Exists(dst),"目标已存在 "+dst);
        Directory.CreateDirectory(dst);
        foreach(string p in Files(src)) {
            string target=Combine(dst,GetRelativePath(src,p));
            Directory.CreateDirectory(GetDirectoryName(target)); File.Copy(p,target);
        }
    }
    static XElement Meta(string p) {
        string f=Combine(p,"filelist.xml"); Plain(f);
        using var read=XmlReader.Create(f,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null,MaxCharactersInDocument=32*1024*1024 });
        read.MoveToContent(); Check(read.LocalName.Equals("contentpackage",StringComparison.OrdinalIgnoreCase),"无效的模组清单");
        var el=new XElement("meta"); while(read.MoveToNextAttribute()) if(read.Prefix=="" && read.LocalName!="xmlns") el.SetAttributeValue(read.LocalName.ToLowerInvariant(),read.Value);
        return el;
    }
    static string Attr(XElement x,string key,string fallback="")=>x?.Attribute(key)?.Value??fallback;
    static XElement TryMeta(string p) { try {return Meta(p);} catch {return null;} }
    static Dictionary<string,(string manifest,long updated,bool waiting)> Catalog() {
        var result=new Dictionary<string,(string manifest,long updated,bool waiting)>();
        string path=Combine(workshop,"appworkshop_602960.acf");
        if(!File.Exists(path)) return result;
        var sections=File.ReadAllText(path).Split("\"WorkshopItemDetails\"");
        for(int i=0;i<sections.Length;i++) foreach(Match m in Regex.Matches(sections[i],"\"([0-9]+)\"\\s*\\{([^{}]*)\\}")) {
            string Value(string key)=>Regex.Match(m.Groups[2].Value,"\""+key+"\"\\s*\"([0-9]+)\"").Groups[1].Value;
            var id=m.Groups[1].Value;
            if(i==0) {
                string v=Value("manifest"); if(v!="" && v!="0" && long.TryParse(Value("timeupdated"),out var t)) result[id]=(v,t,false);
            } else {
                var latest=Value("latest_manifest");
                if(latest!="" && latest!="0" && result.TryGetValue(id,out var item) && latest!=item.manifest)
                    result[id]=(item.manifest,item.updated,true);
            }
        }
        return result;
    }
    static string Hash(string dir) {
        Parents(dir); Plain(Combine(dir,"filelist.xml"));
        using var aggregate=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(string name in Files(dir).Select(p=>GetRelativePath(dir,p).Replace('\\','/')).OrderBy(p=>p,StringComparer.Ordinal)) {
            aggregate.AppendData(Encoding.UTF8.GetBytes(name+"\0"));
            using var input=File.OpenRead(Combine(dir,name));
            aggregate.AppendData(SHA256.HashData(input));
        }
        return Convert.ToHexString(aggregate.GetHashAndReset());
    }
    static string SafeHash(string dir) {
        try {return Hash(dir);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException){return "";}
    }
    static string Backup(string id)=>cfg.Legacy==""?null:Combine(cfg.Legacy,id);
    static string Saved(string id)=>cfg.Snapshot.TryGetValue(id,out var hash)?Combine(Vault,id,hash):null;
    static string Previous(string id) {
        if(Saved(id) is string saved && Directory.Exists(saved)) return saved;
        return cfg.Backup.ContainsKey(id) && Directory.Exists(Backup(id)) ? Backup(id):null;
    }
    static string Expected(string id,string path)=>path==Backup(id)?cfg.Backup[id]:cfg.Snapshot[id];
    static readonly Dictionary<string,string> shown=new(), mounted=new(), trusted=new();
    internal static string[] Sources { get {lock(Gate)return mounted.Values.ToArray();} }
    internal static bool IsProtected(string p)=>Under(GetFullPath(p),steam)||Under(GetFullPath(p),Vault)||(cfg.Legacy!=""&&Under(GetFullPath(p),cfg.Legacy));
    internal static void SetMetadata(XDocument xml,string path) {
        string dir=GetDirectoryName(GetFullPath(path));string id=GetFileName(dir);
        if(!Under(dir,steam)) id=mounted.FirstOrDefault(e=>string.Equals(e.Value,dir,StringComparison.OrdinalIgnoreCase)).Key;
        if(id==null || !mounted.TryGetValue(id,out var selected)||!string.Equals(dir,selected,StringComparison.OrdinalIgnoreCase))return;
        var root=xml.Root;
        root.Attributes().Where(a=>a.Name.LocalName.Equals("steamworkshopid",StringComparison.OrdinalIgnoreCase)).Remove();
        root.SetAttributeValue("steamworkshopid",id);
        if(string.IsNullOrWhiteSpace(Attr(root,"name")))root.SetAttributeValue("name",id);
        if(Under(dir,steam))root.SetAttributeValue("installtime",Directory.GetLastWriteTimeUtc(dir).Subtract(DateTime.UnixEpoch).Ticks/TimeSpan.TicksPerSecond);
    }
    static bool Ready(string id)=>!Directory.Exists(Combine(workshop,"downloads","602960",id));
    static string Stamp(string id,string manifest) {
        var f=new FileInfo(Combine(steam,id,"filelist.xml"));
        return f.Exists?$"{manifest}:{f.Length}:{f.LastWriteTimeUtc.Ticks}":"";
    }
    public static long CatalogTime=>File.GetLastWriteTimeUtc(Combine(workshop,"appworkshop_602960.acf")).Ticks;
    static readonly Dictionary<string,string> reports=new(), scannedStamp=new();
    static void SelectPackages() {
        var items=Catalog();
        var ids=Ids(steam).Union(cfg.Pins).Union(cfg.Backup.Keys).Union(cfg.Versions.Keys).Where(id=>id!=CDS).ToArray();
        foreach(string id in ids) {
            Valid(id);if(cfg.Removed.Contains(id)) continue;
            if(!cfg.Pins.Contains(id)&&!cfg.Blocked.Contains(id)&&cfg.Versions.TryGetValue(id,out var expected)&&items.TryGetValue(id,out var item)&&Ready(id)
                &&cfg.Stamps.TryGetValue(id,out var approved)&&approved.Length>0&&Stamp(id,item.manifest)==approved) {
                mounted[id]=Combine(steam,id);trusted[id]=expected;continue;
            }
            var prev=Previous(id);
            if(prev==null || cfg.BadBackup.Contains(id) || (cfg.Pins.Contains(id)&&prev!=Saved(id)))continue;
            Parents(prev);if(!File.Exists(Combine(prev,"filelist.xml")))continue;
            mounted[id]=prev;trusted[id]=Expected(id,prev);
        }
        int direct=mounted.Values.Count(p=>Under(p,steam));
        Status+=$" 直读 {direct} · 旧版或冻结 {mounted.Count-direct} · 未载入 {ids.Length-mounted.Count} · SHA-256 未扫描";
    }
    public static DockRow[] Rescan(string[] enabledPaths) {
        lock(Gate) {
            var enabled=enabledPaths.Select(GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var items=Catalog(); var rows=List();
            var targets=new Dictionary<string,List<string>>();
            var jobs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in rows) {
                string id=row.Id,path=mounted.GetValueOrDefault(id),live=Combine(steam,id);
                bool loaded=path!=null&&enabled.Contains(path);
                bool update=!row.Removed&&row.Pending!="remove"&&!row.Waiting&&row.Latest!=""&&(row.Pending=="adopt" || (!cfg.Removed.Contains(id)&&row.Changed&&
                    (row.Current!=""&&row.Current!=row.Latest || cfg.Blocked.Contains(id) || cfg.Stamps.TryGetValue(id,out var prior)&&prior!=Stamp(id,items[id].manifest))));
                if(!loaded&&!update)continue;
                var paths=targets[id]=new List<string>();
                if(loaded)paths.Add(path);
                if(update&&!paths.Contains(live))paths.Add(live);
                jobs.UnionWith(paths);
            }
            var hashes=new System.Collections.Concurrent.ConcurrentDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(jobs,new ParallelOptions{MaxDegreeOfParallelism=4},p=>hashes[p]=SafeHash(p));
            shown.Clear(); reports.Clear(); scannedStamp.Clear();int faults=0;
            Edit(()=>{
                foreach(var pair in targets) {
                    string id=pair.Key,live=Combine(steam,id); bool different=false,failed=false,unknown=false;
                    foreach(string p in pair.Value) {
                        var value=hashes[p];bool direct=p==live;
                        if(direct) {shown[id]=value;if(items.TryGetValue(id,out var entry))scannedStamp[id]=Stamp(id,entry.manifest);}
                        var expected=direct?cfg.Versions.GetValueOrDefault(id):trusted[id];
                        if(value=="")failed=true;
                        if(expected==null){unknown=true;continue;}
                        var blocked=direct?cfg.Blocked:cfg.BadBackup;
                        if(value!=expected){different=true;blocked.Add(id);}else blocked.Remove(id);
                    }
                    if(cfg.Queue.TryGetValue(id,out var op)&&op.Action=="adopt"&&shown.TryGetValue(id,out var checkedHash)&&!op.Stamp.EndsWith("/"+checkedHash,StringComparison.Ordinal))cfg.Queue.Remove(id);
                    if(failed||different)faults++;
                    reports[id]=failed?"读取失败":different?"内容变化":unknown?"待核对":"校验一致";
                }
            });
            Status=$"SHA-256 已扫 {targets.Count} 项（{jobs.Count} 份），变化或失败 {faults} 项，跳过 {rows.Length-targets.Count} 项";
            return List();
        }
    }
    public static DockRow[] List() {
        lock(Gate) {
            var items=Catalog();var rows=new List<DockRow>();
            var ids=Ids(steam).Union(mounted.Keys).Union(cfg.Pins).Union(cfg.Removed).Union(cfg.Backup.Keys).Where(i=>i!=CDS).ToArray();
            foreach(string id in ids) {
                Valid(id);string path=mounted.GetValueOrDefault(id);var prev=Previous(id);
                var old=path==null?null:TryMeta(path); var next=TryMeta(Combine(steam,id));
                string hash=shown.GetValueOrDefault(id)??"";
                var row=new DockRow { Id=id,Name=Attr(old??next??(prev==null?null:TryMeta(prev)),"name",id),Current=old==null?"":Attr(old,"modversion","?"),
                    Pinned=cfg.Pins.Contains(id), Pending=cfg.Queue.GetValueOrDefault(id)?.Action??"",CanRestore=prev!=null && prev!=path,
                    IsBackup=path!=null&&!Under(path,steam),Damaged=(!cfg.Pins.Contains(id)&&cfg.Blocked.Contains(id))||cfg.BadBackup.Contains(id),Fingerprint=hash,ScanResult=reports.GetValueOrDefault(id)??"" };
                if(items.TryGetValue(id,out var item) && (item.waiting || next==null || !Ready(id))) row.Waiting=row.Changed=true;
                else if(next!=null&&items.ContainsKey(id)) {
                    row.Latest=Attr(next,"modversion","?");
                    row.Changed=old==null||row.IsBackup||row.Damaged||cfg.Stamps.GetValueOrDefault(id)!=Stamp(id,item.manifest);
                    if(row.Pinned && !row.Damaged && cfg.Snapshot.GetValueOrDefault(id)==cfg.Versions.GetValueOrDefault(id) && cfg.Stamps.GetValueOrDefault(id)==Stamp(id,item.manifest))row.Changed=false;
                }
                row.Removed=cfg.Removed.Contains(id)&&row.Pending=="";
                row.Declared=Attr(next,"steamworkshopid");
                row.Conflict=row.Declared!=""&&row.Declared!="0"&&row.Declared!=id;
                row.Seen=row.Latest==""?"":Stamp(id,item.manifest);
                if(row.IsBackup&&!row.Damaged&&row.Seen!=""&&cfg.KeptLocal.GetValueOrDefault(id)==row.Seen)row.Changed=false;
                if(row.Removed||row.Pending=="remove") row.Changed=false;
                rows.Add(row);
            }
            return rows.OrderByDescending(r=>r.Changed).ThenBy(r=>r.Name).ToArray();
        }
    }
    static string Capture(string id) {
        Check(mounted.TryGetValue(id,out var from),"没有可用的当前版本");
        var expected=trusted[id]; string dst=Combine(Vault,id,expected);Parents(dst);
        if(!Directory.Exists(dst)) {
            string tmp=Combine(Root,"Stage-"+NewId());Copy(from,tmp);
            Check(Hash(tmp)==expected,"当前内容已改变，冻结未完成。请先重新核对");
            Directory.CreateDirectory(GetDirectoryName(dst)); Directory.Move(tmp,dst);
        } else Check(Hash(dst)==expected,"已保存的版本校验未通过");
        return expected;
    }
    public static void Pin(string id,bool value)=>Edit(()=>{
        Valid(id);
        if(value) {
            cfg.Snapshot[id]=Capture(id);cfg.Pins.Add(id);cfg.Queue.Remove(id);cfg.BadBackup.Remove(id);
        } else {cfg.Pins.Remove(id);cfg.KeptLocal.Remove(id);}
    });
    static string Download(string id,string confirmed,string seen) {
        Check(Catalog().TryGetValue(id,out var item)&&!item.waiting&&Ready(id),"Steam 还未完成下载，请稍后再审核");
        var dir=Combine(steam,id);var hash=Hash(dir);
        var meta=Meta(dir);string stated=Attr(meta,"steamworkshopid");
        Check(stated==id||stated==""||stated=="0"||Numeric(stated)&&confirmed==stated&&seen!="","清单编号与下载编号不同，请重新打开版本选择并确认");
        Check(seen==""||seen==Stamp(id,item.manifest),"下载记录已变，请重新打开列表");
        Check(Version.TryParse(Attr(meta,"gameversion"),out var v)&&v>=new Version(0,18,3),"旧格式需要原版路径转换");
        return Stamp(id,item.manifest)+"/"+hash;
    }
    public static void Queue(string id,string action,string confirmed="",string seen="")=>Edit(()=>{
        Valid(id);
        if(action=="cancel") {cfg.Queue.Remove(id);return;}
        Check(!cfg.Pins.Contains(id),"请先解冻");
        string stamp="";
        switch(action) {
            case "adopt": stamp=Download(id,confirmed,seen);Check(!shown.TryGetValue(id,out var previous)||previous==stamp.Split('/')[1]&&scannedStamp.GetValueOrDefault(id)==stamp.Split('/')[0],"内容已变化，请重新扫描并审核");break;
            case "remove":
                if(mounted.ContainsKey(id)&&mounted[id]!=Previous(id))cfg.Snapshot[id]=Capture(id);break;
            case "restore":var prev=Previous(id);Check(prev!=null,"没有旧版本");stamp=Expected(id,prev);Check(Hash(prev)==stamp,"备份校验失败");break;
            default: throw new ArgumentException("未知操作");
        }
        cfg.Queue[id]=new Operation{Action=action,Stamp=stamp};
    });
    static void Validate(string id,Operation op) {
        Check(!cfg.Pins.Contains(id),"已冻结");
        if(op.Action=="adopt")Check(Catalog().TryGetValue(id,out var item)&&!item.waiting&&Ready(id)&&Stamp(id,item.manifest)==op.Stamp.Split('/')[0],"内容已变化，请重新审核");
        else if(op.Action=="restore")Check(Previous(id) is string p&&Expected(id,p)==op.Stamp&&!cfg.BadBackup.Contains(id),"旧版记录已变化");
        else Check(op.Action=="remove","未知操作");
    }
    static void Commit(string id,Operation op)=>Edit(()=>{
        cfg.Queue.Remove(id);cfg.Removed.Remove(id);cfg.Versions.Remove(id);
        cfg.KeptLocal.Remove(id);
        if(op.Action=="restore"&&Catalog().TryGetValue(id,out var current)&&!current.waiting&&Ready(id))cfg.KeptLocal[id]=Stamp(id,current.manifest);
        if(op.Action=="adopt"){cfg.Stamps[id]=op.Stamp.Split('/')[0];cfg.Versions[id]=op.Stamp.Split('/')[1];cfg.Blocked.Remove(id);}
        if(op.Action=="remove")cfg.Removed.Add(id);
    });
    static void Apply(string id,Operation op) {
        Valid(id);
        try {
            Validate(id,op);Commit(id,op);
        } catch(Exception ex) {
            Edit(()=>cfg.Queue.Remove(id)); Status+=$" {id} 未执行，{ex.Message}。";
        }
    }
    // A queued operation remains available at startup when live replacement is unsafe.
    public static string TryLive(string id,Func<string,string,Action> replace) {
        lock(Gate) {
            Valid(id); Check(cfg.Queue.TryGetValue(id,out var op),"操作已取消");
            try { Validate(id,op); } catch { Edit(()=>cfg.Queue.Remove(id));throw; }
            var old=mounted.GetValueOrDefault(id);var oldHash=trusted.GetValueOrDefault(id);
            var next=op.Action=="adopt"?Combine(steam,id):op.Action=="restore"?Previous(id):null;
            void Set(string dir,string hash) {
                if(dir==null){mounted.Remove(id);trusted.Remove(id);}
                else {mounted[id]=dir; trusted[id]=hash;}
            }
            Action undo=null;
            try {
                Set(next,op.Action=="adopt"?op.Stamp.Split('/')[1]:op.Stamp);
                undo=replace(old,next);Validate(id,op);Commit(id,op);
                reports.Remove(id);shown.Remove(id);scannedStamp.Remove(id);
                Status=$"{id} 已立即生效";return "";
            } catch(Exception e) {
                Set(old,oldHash);undo?.Invoke();
                Status=$"{id} 待手动重启";return e.GetBaseException().Message;
            }
        }
    }
    public static bool ContainsCode(string dir) {
        if(dir==null)return false;
        return Files(dir).Any(p=>GetExtension(p).ToLowerInvariant() is ".lua" or ".cs" or ".dll" or ".exe" or ".so" or ".dylib" or ".csx" || GetFileName(p).Equals("PluginInfo.xml",StringComparison.OrdinalIgnoreCase));
    }
    public static bool CanRefresh(string id) {
        lock(Gate) {
            var op=cfg.Queue[id];var next=op.Action=="adopt"?Combine(steam,id):op.Action=="restore"?Previous(id):null;
            try{return !ContainsCode(mounted.GetValueOrDefault(id))&&!ContainsCode(next);}catch{return false;}
        }
    }
    public static bool AnyCache=>Ids(cache).Any();
    public static bool HasCache {
        get {
            long bytes=0;
            foreach(var id in Ids(cache)) foreach(var f in Files(Combine(cache,id))) {
                bytes+=new FileInfo(f).Length; if(bytes>=1048576) return true;
            }
            return false;
        }
    }
    // Compare only when clearing a redundant installed copy. Never delete unique files.
    static bool Same(string a,string b) {
        if(!Directory.Exists(b)) return false;
        Parents(b); var files=Files(b).Select(x=>GetRelativePath(b,x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        byte[] x=new byte[131072], y=new byte[131072];
        foreach(var f in Files(a)) {
            string rel=GetRelativePath(a,f); if(!files.Remove(rel)) return false;
            using var l=File.OpenRead(f); using var r=File.OpenRead(Combine(b,rel));
            if(l.Length!=r.Length) return false;
            int n; while((n=l.ReadAtLeast(x,x.Length,false))!=0) {
                r.ReadExactly(y.AsSpan(0,n)); if(!x.AsSpan(0,n).SequenceEqual(y.AsSpan(0,n))) return false;
            }
        }
        return files.Count==0;
    }
    public static void Cleanup() {
        lock(Gate) {
            Check(editor!=null,"请在客户端清理"); Parents(cache);
            int done=0, skipped=0; long freed=0;
            foreach(var id in Ids(cache).ToArray()) {
                string src=Combine(cache,id);
                try {
                    if(!File.Exists(Combine(src,"filelist.xml"))||(!Same(src,Combine(Active,id))&&!Same(src,Combine(Vault,id)) && (cfg.Legacy=="" || !Same(src,Combine(cfg.Legacy,id))))) {skipped++;continue;}
                    long size=Files(src).Sum(p=>new FileInfo(p).Length);
                    Directory.Delete(src,true); freed+=size; done++;
                } catch(IOException) { skipped++; } catch(UnauthorizedAccessException) { skipped++; }
            }
            Status=$"已清理 {done} 项，释放 {freed/1048576.0:F1} MiB。保留 {skipped} 项差异或占用副本。";
        }
    }
}
