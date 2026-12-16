using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using Barotrauma;
using Barotrauma.Steam;
using HarmonyLib;
using Microsoft.Xna.Framework;

// Client only. Harmony targets include two non-public menu classes in Barotrauma 1.15.38.1.
public static class FrostDockUI
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly object Marker = new object();
    static bool prompted, busy;
    static FieldInfo workshopItem;
    static MethodInfo overlay;
    static GUIMessageBox review;
    static GUIButton bulkButton, mainButton;
    static int pendingCount, revision;
    static long nextCheck, lastCatalog=-1;
    static Task<(long time,int count)> reading;
    static int readRevision;
    static string hint="";

    static void SetPending(int count) {
        pendingCount=count;
        hint=$"FrostDock · {count} 项待审核";
        if(bulkButton!=null){bulkButton.Enabled=bulkButton.Visible=count>0;bulkButton.ToolTip=hint;}
        if(mainButton!=null){mainButton.Visible=count>0;mainButton.ToolTip=hint;}
    }
    static void Publish(DockRow[] rows) {
        revision++;
        SetPending(rows.Count(NeedsReview));
    }
    // Only poll Steam's manifest timestamp off the UI thread. A late read must not undo a decision.
    static void CheckUpdates() {
        if(reading!=null && reading.IsCompleted) {
            if(reading.IsCompletedSuccessfully && readRevision==revision) {
                var result=reading.Result;
                lastCatalog=result.time;
                if(result.count>=0)SetPending(result.count);
            } else { _=reading.Exception;lastCatalog=-1; }
            reading=null;
        }
        if(reading!=null || busy || Environment.TickCount64<nextCheck)return;
        nextCheck=Environment.TickCount64+15000;
        readRevision=revision;
        long previous=lastCatalog;
        reading=Task.Run(()=>{
            long time=Dock.CatalogTime;
            return (time,time==previous?-1:Dock.List().Count(NeedsReview));
        });
    }

    public static void Install(Harmony h)
    {
        var client = typeof(GUIButton).Assembly;
        var settings = client.GetType("Barotrauma.SettingsMenu", true);
        var mutable = client.GetType("Barotrauma.Steam.MutableWorkshopMenu", true);
        overlay = AccessTools.Method(client.GetType("Barotrauma.Steam.SteamManager",true), "OverlayCustomUrl");
        var single = mutable.GetNestedTypes(Flags).SelectMany(t=>t.GetMethods(Flags))
            .Single(m=>m.Name.StartsWith("<PopulateFrameWithItemInfo>g__reinstallAction|",StringComparison.Ordinal));
        workshopItem = single.DeclaringType.GetField("workshopItem",Flags) ?? throw new MissingFieldException("workshopItem");
        HarmonyMethod Hook(string s) => new HarmonyMethod(AccessTools.Method(typeof(FrostDockUI),s));
        h.Patch(AccessTools.Method(typeof(BulkDownloader),"PrepareUpdates"),prefix:Hook(nameof(Bulk)));
        h.Patch(single,prefix:Hook(nameof(Single)));
        h.Patch(AccessTools.Method(mutable,"PopulateInstalledModLists"),postfix:Hook(nameof(KeepUpdateAvailable)));
        h.Patch(AccessTools.Method(settings,"RecreateModSettingsTab"),postfix:Hook(nameof(Settings)));
        h.Patch(AccessTools.Method(typeof(MainMenuScreen),"Update"),postfix:Hook(nameof(MainMenu)));
    }

    static bool Bulk() { Guard(()=>Open("",true)); return false; }
    static bool Single(object __instance,ref bool __result)
    {
        __result=false;
        Guard(()=> {
            var item=(Steamworks.Ugc.Item)workshopItem.GetValue(__instance);
            Open(((ulong)item.Id).ToString(),false);
        });
        return false;
    }
    static void KeepUpdateAvailable(Option<GUIButton> ___bulkUpdateButtonOption)
    {
        if (___bulkUpdateButtonOption.TryUnwrap(out GUIButton button)) {
            bulkButton=button;
            SetPending(pendingCount);
            CheckUpdates();
        }
    }
    static void MainMenu(GUIButton ___modUpdatesButton, GUIButton ___modsButton)
    {
        mainButton=___modUpdatesButton;
        CheckUpdates();
        if(bulkButton!=null && (bulkButton.Visible!=(pendingCount>0)||bulkButton.Enabled!=(pendingCount>0)))SetPending(pendingCount);
        if(pendingCount==0) ___modUpdatesButton.Visible=false;
        else if (!___modUpdatesButton.Visible) {
            ___modUpdatesButton.Visible=true;
            int x=___modsButton.Font.MeasureString(___modsButton.Text).ToPoint().X+GUI.IntScale(25);
            ___modUpdatesButton.RectTransform.AbsoluteOffset=new Point(x,(___modsButton.Rect.Height-___modUpdatesButton.Rect.Height)/2);
        }
        if (prompted || busy || GUIMessageBox.MessageBoxes.Count!=0) return;
        prompted=true;
        ___modUpdatesButton.ToolTip=hint;
        Guard(()=> { if(Dock.AskCleanup && Dock.HasCache) CleanupPrompt(true); });
    }

    // Wrap only our own row. The game's listener casts every other row to ContentPackage.
    static void Settings(object __instance)
    {
        Guard(()=> {
            var tabs=(IDictionary)__instance.GetType().GetField("tabContents",Flags).GetValue(__instance);
            var key=tabs.Keys.Cast<object>().Single(k=>k.ToString()=="ModSettings");
            var pair=tabs[key];
            var frame=(GUIFrame)pair.GetType().GetField("Item2").GetValue(pair);
            var lists=frame.GetAllChildren<GUIListBox>().Take(2).ToArray();
            var left=lists[0]; var right=lists[1];
            if (left.Content.Children.Any(c=>ReferenceEquals(c.UserData,Marker))) return;
            var reset=right.Parent.Children.OfType<GUIButton>().FirstOrDefault();
            var previous=left.OnSelected;
            left.OnSelected=(c,o)=> {
                if (!ReferenceEquals(c?.UserData,Marker)) return previous?.Invoke(c,o)??false;
                Guard(()=> {
                    if(reset!=null) reset.Visible=false;
                    right.ClearChildren();
                    var panel=new GUILayoutGroup(Size(right.Content,1,.98f)){Stretch=false,RelativeSpacing=.019f};
                    Label(panel,1,.10f,"FrostDock  /  本地工坊",GUIStyle.TextColorBright);
                    Label(panel,1,.07f,"每次更新单独确认。冻结的模组会保留当前版本。",null);
                    Button(panel,1,.11f,"查看模组和审核更新",()=>Open("",false));
                    Label(panel,1,.08f,"当前目录    "+Dock.Root,null);
                    var pathLabel=Label(panel,1,.08f,"下次启动    "+NextPath(),null);
                    Button(panel,1,.10f,"修改存储目录",()=>PathDialog(()=> {
                        var text="下次启动    "+NextPath();
                        pathLabel.Text=text; pathLabel.ToolTip=text;
                    }));
                    Button(panel,1,.10f,"检查并清理 C 盘旧副本",()=>CleanupPrompt(false));
                    var ask=Button(panel,1,.10f,"",()=>{});
                    void Refresh()=>ask.Text="启动时提示清理    "+(Dock.AskCleanup?"开启":"关闭");
                    ask.OnClicked=(b,d)=> { Guard(()=>{Dock.AskCleanup=!Dock.AskCleanup; Refresh();}); return true; };
                    Refresh();
                    Label(panel,1,.08f,Dock.Status,null);
                });
                return true;
            };
            var entry=new GUITextBlock(Size(left.Content,1,.07f),"FrostDock",GUIStyle.TextColorBright) {
                UserData=Marker, CanBeFocused=true, AutoScaleHorizontal=true
            };
            entry.SetAsFirstChild();
            if(left.SelectedComponent==null) left.Select(0);
        });
    }

    static RectTransform Size(GUIComponent parent,float w,float h) => new RectTransform(new Vector2(w,h),parent.RectTransform);
    static GUITextBlock Label(GUIComponent parent,float w,float h,string text,Color? tint) =>
        new GUITextBlock(Size(parent,w,h),text??"",tint,GUIStyle.SmallFont) {AutoScaleHorizontal=true,ToolTip=text??""};
    static GUIButton Button(GUIComponent parent,float w,float h,string text,Action click,bool enabled=true) {
        var button=new GUIButton(Size(parent,w,h),text,Alignment.Center,"GUIButtonSmall") {
            Enabled=enabled, OnClicked=(b,o)=> {if(!busy) Guard(click); return true;}
        };
        button.TextBlock.AutoScaleHorizontal=true;
        return button;
    }
    static GUILayoutGroup Line(GUIComponent parent,float height) => new GUILayoutGroup(Size(parent,1,height),true,Anchor.CenterLeft) { AbsoluteSpacing=4 };
    static void Guard(Action action) {
        try { action(); }
        catch(Exception ex) { Info("操作未完成",ex.GetBaseException().Message); }
    }
    static void Info(string title,string text) {
        new GUIMessageBox("FrostDock  /  "+title,text??"") {DrawOnTop=true};
    }
    static GUIMessageBox Modal(float width,float height) {
        var box=new GUIMessageBox("FrostDock","",Array.Empty<LocalizedString>(),new Vector2(width,height)){DrawOnTop=true};
        box.Content.ClearChildren();
        box.Content.AbsoluteSpacing=0;
        box.Content.Stretch=false;
        return box;
    }
    static void Confirm(string title,string body,string yes,Action action,bool never=false) {
        LocalizedString[] options=never?new LocalizedString[]{yes,"稍后再说","不再提醒"}:new LocalizedString[]{yes,"取消"};
        var msg=new GUIMessageBox(title,body,options,new Vector2(Math.Clamp(640f/GameMain.GraphicsWidth,.34f,.62f),0)) {DrawOnTop=true};
        msg.Buttons[0].OnClicked=(b,o)=> {msg.Close();Guard(action);return true;};
        msg.Buttons[1].OnClicked=msg.Close;
        if(never) msg.Buttons[2].OnClicked=(b,o)=> {msg.Close(); Guard(()=>Dock.AskCleanup=false); return true;};
    }
    static void Background<T>(string caption,Func<T> worker,Action<T> complete) {
        if(busy) return;
        var wait=new GUIMessageBox("FrostDock",caption,Array.Empty<LocalizedString>()){DrawOnTop=true};
        busy=true;
        Task.Run(worker).ContinueWith(task=>CrossThread.RequestExecutionOnMainThread(()=> {
            busy=false;
            Guard(()=> { wait.Close(); complete(task.GetAwaiter().GetResult()); });
        }),TaskScheduler.Default);
    }
    static void CleanupPrompt(bool first) {
        if(!first && !Dock.AnyCache) {Info("旧副本","没有找到可处理的旧工坊副本。");return;}
        Confirm("清理 C 盘旧工坊副本？","只清理已确认有备份的旧安装副本。保留本地工坊目录、Steam 下载和存档。检查可能需要数十秒，完成前请保持游戏运行。","确认清理",()=>
            Background("正在核对备份并清理旧副本…",()=> { Dock.Cleanup(); return Dock.Status; },s=>Info("清理结果",s)),first);
    }
    static string NextPath()=>string.IsNullOrWhiteSpace(Dock.NextRoot)?Dock.Root:Dock.NextRoot;
    static void PathDialog(Action saved=null) {
        var current=Dock.Root; var next=NextPath(); var original=Dock.DefaultRoot;
        var msg=Modal(Math.Clamp(800f/GameMain.GraphicsWidth,.42f,.72f),Math.Clamp(310f/GameMain.GraphicsHeight,.29f,.46f)); var body=msg.Content;
        Label(body,1,.19f,"FrostDock  /  存储目录",GUIStyle.TextColorBright);
        Label(body,1,.17f,"当前位置    "+current,null);
        Label(body,1,.16f,"填写本地空目录的绝对路径，下次启动时生效。旧目录会保留。",null);
        var edit=new GUITextBox(Size(body,1,.19f),next) {OverflowClip=true};
        var line=Line(body,.26f);
        Button(line,.36f,.75f,"填入默认路径",()=>edit.Text=original);
        Button(line,.30f,.75f,"保存路径",()=> {
            if(busy) return;
            Dock.SetRoot(edit.Text.Trim());
            msg.Close();
            saved?.Invoke();
            Info("路径已保存","下次启动使用\n"+NextPath());
        });
        Button(line,.30f,.75f,"取消",()=>msg.Close());
    }

    static void Open(string search,bool changed) {
        if(busy || (review!=null && !review.Closed && GUIMessageBox.MessageBoxes.Contains(review))) return;
        Background("正在读取本地版本和 Steam 下载记录…",Dock.List,rows=>new Browser(search,changed).Show(rows));
    }
    static void Steam(string id) {
        if(!ulong.TryParse(id,out var n) || n==0) throw new ArgumentException("工坊 ID 无效");
        var url="https://steamcommunity.com/sharedfiles/filedetails/?id="+n;
        if(overlay?.Invoke(null,new object[]{url}) is true) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});
    }
    static string State(DockRow row) {
        if(row.Removed)return "已移出";
        if(!string.IsNullOrEmpty(row.Pending)) return row.Pending switch {"adopt"=>"待采用", "remove"=>"待移出", "restore"=>"待恢复", _=>row.Pending};
        if(row.Waiting) return row.Pinned?"冻结 · 待下载":"等待下载";
        if(row.Damaged)return row.ScanResult==""?"上次校验异常":row.ScanResult;
        if(row.Pinned) return "仅用本地";
        if(row.Conflict && row.Changed)return "编号不同";
        if(row.IsBackup)return row.Changed?"旧版待核对":"已恢复";
        if(string.IsNullOrEmpty(row.Current)) return string.IsNullOrEmpty(row.Latest)?"未安装":"新下载";
        if(string.IsNullOrEmpty(row.Latest)) return "仅本地";
        return row.Changed?"待核对":row.ScanResult==""?"未扫描":row.ScanResult;
    }
    static string Version(string v)=>string.IsNullOrWhiteSpace(v)?"—":v;
    static bool NeedsReview(DockRow r)=>r.Review;
    static object ActiveMenu() {
        var type=typeof(GUIButton).Assembly.GetType("Barotrauma.SettingsMenu",true);
        var settings=AccessTools.Property(type,"Instance")?.GetValue(null)??AccessTools.Field(type,"Instance")?.GetValue(null);
        return settings==null?null:AccessTools.Field(type,"WorkshopMenu").GetValue(settings);
    }
    static Action Swap(string before,string after,bool contentOnly,bool test=false) {
        if(!test && (!(Screen.Selected is MainMenuScreen)||GameMain.NetworkMember!=null))throw new InvalidOperationException("请先结束联机或离开当前对局");
        var menu=test?null:ActiveMenu();
        if(menu!=null && AccessTools.Method(menu.GetType(),"HasUnsavedModListChanges")?.Invoke(menu,null) is true)
            throw new InvalidOperationException("模组页还有未应用的改动");
        var source=ContentPackageManager.WorkshopPackages;
        var old=before==null?null:source.SingleOrDefault(p=>String.Equals(Path.GetFullPath(p.Dir),before,StringComparison.OrdinalIgnoreCase));
        if(old is CorePackage)throw new InvalidOperationException("核心包需要重新启动游戏");
        var enabled=ContentPackageManager.EnabledPackages.Regular.ToArray();
        int index=old is RegularPackage r?Array.IndexOf(enabled,r):-1;
        if(index>=0 && (after==null||!contentOnly))throw new InvalidOperationException(after==null?"当前启用的模组需要卸载":"已启用的代码模组无法安全热替换");
        if(before!=null && old==null)throw new InvalidOperationException("原模组不在游戏列表中");
        RegularPackage next=null;
        if(after!=null){
            var loaded=ContentPackage.TryLoad(Path.Combine(after,"filelist.xml").Replace('\\','/'));
            if(!loaded.TryUnwrapSuccess(out var parsed)||parsed is not RegularPackage valid||valid.FatalLoadErrors.Any())
                throw new InvalidOperationException("新清单有错误或属于核心包");
            next=valid;
            if(index>=0 && (next.FilesThatShouldPromptWarning.Any()||next.Dependencies.Any()||old.Dependencies.Any()))
                throw new InvalidOperationException("此模组有代码许可或依赖需要重新检查");
        }
        var set=(HashSet<RegularPackage>)AccessTools.Field(source.GetType(),"regularPackages").GetValue(source);
        bool added=false,removed=false,changed=false;
        void Undo(){
            if(added)set.Remove(next);
            if(removed)set.Add((RegularPackage)old);
            if(changed)ContentPackageManager.EnabledPackages.SetRegular(enabled);
        }
        try {
            if(old is RegularPackage original)removed=set.Remove(original);
            if(next!=null && !(added=set.Add(next)))throw new InvalidOperationException("检测到重复包");
            if(index>=0){
                var desired=enabled.ToArray();desired[index]=next;changed=true;
                ContentPackageManager.EnabledPackages.SetRegular(desired);
                if(!desired.SequenceEqual(ContentPackageManager.EnabledPackages.Regular))throw new InvalidOperationException("游戏未能保持原有模组顺序或依赖");
            }
            return Undo;
        } catch {Undo();throw;}
    }
    static string Clip(string text,int limit) {
        var s=(text??"").Replace('\n',' ').Replace('\r',' ').Replace('‖',' ');
        return s.Length<=limit?s:s.Substring(0,limit)+"…";
    }
    sealed class Browser {
        int Count;
        string search;
        bool changesOnly;
        int page;
        DockRow[] rows;
        GUILayoutGroup body,footer;
        GUITextBlock status,position;
        GUIButton filter,prev,next;
        GUITextBox input;
        GUIMessageBox box;
        public Browser(string query,bool changed) { search=query; changesOnly=changed; }
        static (float width,float height,int count) Layout(int w,int h) =>
            (Math.Clamp(1320f/w,.67f,.88f),Math.Clamp(760f/h,.66f,.82f),h<860?4:h<1040?5:6);
        public void Show(DockRow[] data) {
            rows=data;
            var layout=Layout(GameMain.GraphicsWidth,GameMain.GraphicsHeight);
            Count=layout.count;
            box=review=Modal(layout.width,layout.height);
            try {
                var root=box.Content;
                var title=Line(root,.09f);
                Label(title,.51f,1,"FrostDock   /   工坊版本审核",GUIStyle.TextColorBright);
                Button(title,.17f,.78f,"存储目录",()=>PathDialog());
                Button(title,.17f,.78f,"清理旧副本",()=>CleanupPrompt(false));
                Button(title,.13f,.78f,"关闭",()=>box.Close());
                var header=Line(root,.09f);
                Label(header,.13f,1,"名称 / ID",null);
                input=new GUITextBox(Size(header,.35f,.82f),search,createClearButton:true);
                input.OnTextChanged+=(t,v)=> { Guard(()=> {search=v.Trim();page=0;Render();});return true; };
                filter=Button(header,.17f,.82f,"只看变化",()=> {changesOnly=!changesOnly;page=0;Render();});
                Button(header,.17f,.82f,"显示全部",()=> {changesOnly=false;page=0;input.Text=search="";Render();});
                Button(header,.15f,.82f,"扫描",Reload).ToolTip="SHA-256 · 仅扫描当前启用的工坊模组和待更新项";
                status=Label(root,1,.065f,"",null);
                var names=Line(root,.055f);
                Label(names,.255f,1,"模组名称   /   工坊 ID",GUIStyle.TextColorBright);
                Label(names,.17f,1,"本地  →  Steam 下载",GUIStyle.TextColorBright);
                Label(names,.115f,1,"状态",GUIStyle.TextColorBright);
                Label(names,.42f,1,"先查看工坊说明，再逐项确认",GUIStyle.TextColorBright);
                body=new GUILayoutGroup(Size(root,1,.55f)) {Stretch=false};
                footer=new GUILayoutGroup(Size(root,1,.14f)){Stretch=false};
                Render();
            } catch {box.Close();throw;}
        }
        void Reload() {
            var enabled=ContentPackageManager.EnabledPackages.All.Where(p=>p!=null&&ContentPackageManager.WorkshopPackages.Contains(p)).Select(p=>p.Dir).ToArray();
            Background("正在扫描已启用的工坊模组和待更新项…",()=>Dock.Rescan(enabled),data=> {if(!box.Closed){rows=data;Render();}});
        }
        void Work<T>(Func<T> work,Action<T> done) {
            if(busy)return;
            busy=true;
            status.Text="正在核对所选模组…";
            Task.Run(work).ContinueWith(task=>CrossThread.RequestExecutionOnMainThread(()=>{
                busy=false;
                Guard(()=>{try{done(task.GetAwaiter().GetResult());}catch{if(!box.Closed)Render();throw;}});
            }),TaskScheduler.Default);
        }
        void Change(Action action) {
            Work(()=>{action();return Dock.List();},data=>{rows=data;if(!box.Closed)Render();else Publish(data);});
        }
        void Pager() {
            footer.ClearChildren();
            var controls=Line(footer,1);
            prev=Button(controls,.13f,.62f,"上一页",()=> {page--;Render();});
            position=Label(controls,.12f,1,"",null);
            next=Button(controls,.13f,.62f,"下一页",()=> {page++;Render();});
            Label(controls,.58f,1,"本地版会冻结当前内容。待重启项可在「显示全部」撤销。",null);
        }
        GUILayoutGroup Decide(string text) {
            footer.ClearChildren();
            Label(footer,1,.42f,text,GUIStyle.TextColorBright);
            return Line(footer,.58f);
        }
        void Render() {
            Publish(rows);Pager();
            var matches=rows.Where(r=>(!changesOnly||NeedsReview(r)) && (search.Length==0 || r.Id.Contains(search) || r.Name.Contains(search,StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(NeedsReview).ThenBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            int pages=Math.Max(1,(matches.Length+Count-1)/Count);
            page=Math.Clamp(page,0,pages-1);
            prev.Enabled=page>0; next.Enabled=page<pages-1;
            position.Text=$"  {page+1} / {pages}";
            filter.Text=changesOnly?"查看全部状态":"只看待审";
            string report=Dock.Status;
            status.Text=$"待审核 {pendingCount}    ·    显示 {matches.Length} / {rows.Length}    ·    待重启 {rows.Count(r=>!string.IsNullOrEmpty(r.Pending))}    ·    {Clip(report,58)}";
            status.ToolTip=report;
            body.ClearChildren();
            if(matches.Length==0) Label(body,1,.30f,changesOnly&&pendingCount==0?"审核完成。你可以关闭此页，或点「显示全部」管理模组。":"没有匹配的记录。请检查搜索条件，或点击「显示全部」。",null);
            foreach(var r in matches.Skip(page*Count).Take(Count)) Row(r);
        }
        void Row(DockRow r) {
            var line=Line(body,1f/Count);
            var title=new GUILayoutGroup(Size(line,.255f,1)) {Stretch=false};
            Label(title,1,.54f,Clip(r.Name,32),GUIStyle.TextColorBright).ToolTip=r.Name;
            Label(title,1,.40f,r.Id,null);
            string versions=Version(r.Current)+" → "+Version(r.Latest);
            Label(line,.17f,1,versions,null);
            Label(line,.115f,1,State(r),NeedsReview(r)?GUIStyle.Orange:GUIStyle.Green).ToolTip=State(r)+"\n"+(r.ScanResult==""?"本次未扫描":r.ScanResult)+(r.Fingerprint==""?"":"\nSteam SHA-256\n"+r.Fingerprint);
            bool queued=!string.IsNullOrEmpty(r.Pending),free=!r.Pinned&&!queued;
            Button(line,.09f,.74f,"工坊",()=>Steam(r.Id));
            Button(line,.12f,.74f,queued?"撤销":r.Pinned?"解冻":"选版本",()=> {
                if(queued)Change(()=>Dock.Queue(r.Id,"cancel"));
                else if(r.Pinned)Change(()=>Dock.Pin(r.Id,false));
                else Choose(r);
            },queued||r.Pinned||r.Latest!=""||r.Current!="");
            Button(line,.09f,.74f,r.Removed?"退订页":"移出",()=>{if(r.Removed)Steam(r.Id);else Propose(r,"remove","移出");},free);
            Button(line,.09f,.74f,"恢复",()=>Propose(r,"restore","恢复备份"),free&&r.CanRestore);
        }
        void Choose(DockRow r) {
            string note=r.Conflict?$"编号不同！清单 {Clip(r.Declared,22)}，将按工坊编号 {r.Id} 加载，请核对来源。":$"工坊 {r.Id}   请先核对更新来源，选择后直接应用。";
            var actions=Decide(Clip(r.Name,35)+"   ·   "+note);
            Button(actions,.37f,.90f,"采用 Steam 版  "+Version(r.Latest),()=>ApplyNow(r,"adopt"),r.Latest!=""&&!r.Waiting);
            Button(actions,.37f,.90f,"仅用本地并冻结  "+Version(r.Current),()=>Change(()=>Dock.Pin(r.Id,true)),r.Current!="");
            Button(actions,.22f,.90f,"取消",Render);
        }
        void ApplyNow(DockRow r,string action) {
            Work(()=>{
                Dock.Queue(r.Id,action,r.Declared,r.Seen);return Dock.CanRefresh(r.Id);
            },plain=>{
                var reason=Dock.TryLive(r.Id,(from,to)=>Swap(from,to,plain));
                if(reason=="") {
                    Guard(()=>{
                        var menu=ActiveMenu();
                        if(menu!=null)AccessTools.Method(menu.GetType(),"PopulateInstalledModLists")?.Invoke(menu,new object[]{true,true});
                    });
                }
                rows=Dock.List();if(!box.Closed)Render();else Publish(rows);
                if(reason!="")Info("请在方便时手动重启",$"{Clip(r.Name,56)}\n{reason}。本次变更已排队，可在「显示全部」撤销。请自行退出并重新启动游戏。");
                if(action=="remove")Steam(r.Id);
            });
        }
        void Propose(DockRow r,string action,string caption) {
            var actions=Decide($"{Clip(r.Name,35)}  /  {r.Id}    "+(action=="remove"?"移出后隐藏提醒并打开工坊，由你决定是否退订。":"将切回旧版，请先核对存档依赖。"));
            Button(actions,.47f,.90f,"确认"+caption,()=>ApplyNow(r,action));
            Button(actions,.47f,.90f,"取消",Render);
        }
    }
}
