using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using System.Xml.Linq;

// .NET 8 StartupHook. No network client, permission changes or game-file edits.
public static class StartupHook
{
    static readonly string Home = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location);
    static void Require(bool good,string why) { if(!good) throw new InvalidOperationException("FrostDock: "+why); }
    public static void Initialize()
    {
        var game=Assembly.GetEntryAssembly();
        if(game?.GetName().Name is "Barotrauma" or "DedicatedServer") Start(game);
    }
    internal static void Start(Assembly game)
    {
        var log=Path.Combine(Home,game.GetName().Name+".log");
        try {
            bool client=game.GetName().Name=="Barotrauma";
            Apply(game,client);
            File.WriteAllText(log,$"PID={Environment.ProcessId} {DateTime.Now:s} READY | {Dock.Active} | {Dock.Status}");
        } catch(Exception ex) {
            File.WriteAllText(log,$"PID={Environment.ProcessId} {DateTime.Now:s} STOP {ex}");
            throw;
        }
    }
    static bool Skip()=>false;
    static object selected;
    static string[] Directories(string[] original,object instance)=>ReferenceEquals(selected,instance)?Dock.Sources:original;
    static IEnumerable<CodeInstruction> SelectSources(IEnumerable<CodeInstruction> instructions) {
        int count=0;
        foreach(var ins in instructions) {
            yield return ins;
            if(ins.operand is MethodInfo mi && mi.Name=="GetDirectories" && mi.ReturnType==typeof(string[])) {
                count++;
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_0);
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call,AccessTools.Method(typeof(StartupHook),nameof(Directories)));
            }
        }
        Require(count==1,"workshop enumerator not located");
    }
    static void Metadata(XDocument __0,string __1)=>Dock.SetMetadata(__0,__1);
    static bool Protect(string __0)=>!Dock.IsProtected(__0);
    static bool NoTask(ref Task __result) { __result=Task.CompletedTask; return false; }
    static bool NoUpdates<T>(ref Task<IEnumerable<T>> __result) {
        __result=Task.FromResult<IEnumerable<T>>(Array.Empty<T>()); return false;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Apply(Assembly game,bool client)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static;
        var cp=game.GetType("Barotrauma.ContentPackage",true);
        var manager=game.GetType("Barotrauma.ContentPackageManager",true);
        var workshop=game.GetType("Barotrauma.Steam.SteamManager+Workshop",true);
        RuntimeHelpers.RunClassConstructor(cp.TypeHandle);
        var field=cp.GetField("WorkshopModsDir",flags);
        string original=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Daedalic Entertainment GmbH","Barotrauma","WorkshopMods","Installed");
        Require(string.Equals(Path.GetFullPath((string)field.GetValue(null)),original,StringComparison.OrdinalIgnoreCase),"workshop directory already changed");
        // A mod-provided server lives in workshop/content/.../Binary, outside common/Barotrauma.
        // Use the same installed hook location as the host, even when its working directory differs.
        var local=Directory.GetParent(Home);
        var gameRoot=local!=null && local.Name.Equals("LocalMods",StringComparison.OrdinalIgnoreCase)
            ?local.Parent.FullName:Path.GetDirectoryName(game.Location);
        Dock.Open(Home,gameRoot,original,client);
        var Active=Dock.Active.Replace('\\','/');
        AccessTools.StaticFieldRefAccess<string>(field)()=Active;
        Require((string)field.GetValue(null)==Active,"directory not redirected");
        var source=manager.GetField("WorkshopPackages",flags).GetValue(null);
        selected=source;
        var sourceType=source.GetType();
        var directory=sourceType.GetField("directory",BindingFlags.Instance|BindingFlags.NonPublic);
        Require((string)directory.GetValue(source)==Active,"package source initialized too early");
        // Leave invalid snapshots in place for diagnosis instead of deleting them.
        sourceType.GetField("onLoadFail",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(source,null);
        var harmony=new Harmony("local.frostdock.602960");
        harmony.Patch(AccessTools.Method(sourceType,"Refresh"),transpiler:new HarmonyMethod(typeof(StartupHook),nameof(SelectSources)));
        harmony.Patch(AccessTools.Constructor(cp,new[]{typeof(XDocument),typeof(string)}),prefix:new HarmonyMethod(typeof(StartupHook),nameof(Metadata)));
        foreach(var type in new[]{"Barotrauma.IO.Directory","Barotrauma.IO.File"}) {
            var io=game.GetType(type)??AccessTools.TypeByName(type);
            foreach(var method in io.GetMethods(flags).Where(m=>m.Name is "Delete" or "TryDelete" && m.GetParameters().FirstOrDefault()?.ParameterType==typeof(string)))
                harmony.Patch(method,prefix:new HarmonyMethod(typeof(StartupHook),nameof(Protect)));
        }
        foreach(string name in new[]{"InstallMod","DownloadModThenEnqueueInstall","ForceRedownload","Uninstall","NukeDownload","DeleteUnsubscribedMods","DeleteFailedCopies","OnItemDownloadComplete","Reinstall"}) {
            if(!client && (name=="OnItemDownloadComplete" || name=="Reinstall")) continue;
            var methods=workshop.GetMethods(flags).Where(m=>m.Name==name).ToArray();
            Require(methods.Length>0,name);
            foreach(var method in methods) {
                Require(method.ReturnType==typeof(void) || method.ReturnType==typeof(Task),method.ToString());
                var prefix=typeof(StartupHook).GetMethod(method.ReturnType==typeof(void)?nameof(Skip):nameof(NoTask),flags);
                harmony.Patch(method,prefix:new HarmonyMethod(prefix));
            }
        }
        if(client) {
            var ui=Assembly.LoadFrom(Path.Combine(Home,"FrostDock.Client.dll"));
            ui.GetType("FrostDockUI",true).GetMethod("Install",flags).Invoke(null,new object[]{harmony});
            var enqueue=manager.GetMethod("EnqueueWorkshopUpdates",flags);
            var item=enqueue.ReturnType.GenericTypeArguments.Single().GenericTypeArguments.Single();
            harmony.Patch(enqueue,prefix:new HarmonyMethod(typeof(StartupHook).GetMethod(nameof(NoUpdates),flags).MakeGenericMethod(item)));
        }
    }
}
