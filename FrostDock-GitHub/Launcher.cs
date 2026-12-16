using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

static class Launcher {
    static string Quote(string arg) {
        var result=new StringBuilder("\""); int slashes=0;
        foreach(char c in arg) {
            if(c=='\\') {slashes++; continue;}
            result.Append('\\',c=='"'?slashes*2+1:slashes); slashes=0; result.Append(c);
        }
        return result.Append('\\',slashes*2).Append('"').ToString();
    }
    [STAThread] static int Main(string[] args) {
        try {
            string home=AppDomain.CurrentDomain.BaseDirectory;
            string game=Path.GetFullPath(Path.Combine(home,"..",".."));
            string exe=args.Length==0?Path.Combine(game,"Barotrauma.exe"):Path.GetFullPath(args[0]);
            string hook=Path.Combine(home,"FrostDock.dll");
            if(!String.Equals(exe,Path.Combine(game,"Barotrauma.exe"),StringComparison.OrdinalIgnoreCase) &&
               !String.Equals(exe,Path.Combine(game,"DedicatedServer.exe"),StringComparison.OrdinalIgnoreCase))
                throw new Exception("启动目标应为本游戏目录的客户端或服务器。");
            if(!File.Exists(exe)||!File.Exists(hook)||!File.Exists(Path.Combine(home,"FrostDock.Client.dll")))
                throw new Exception("请先将完整程序放到游戏的 LocalMods\\FrostDock 文件夹。");
            if(!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS")))
                throw new Exception("已配置其他 .NET 启动钩子，请先核对启动设置。");
            var command=new StringBuilder();
            for(int i=1;i<args.Length;i++) command.Append(Quote(args[i])).Append(' ');
            var info=new ProcessStartInfo(exe,command.ToString()){UseShellExecute=false,WorkingDirectory=game};
            info.EnvironmentVariables["DOTNET_STARTUP_HOOKS"]=hook;
            using(var process=Process.Start(info)) {
                process.WaitForExit();
                if(process.ExitCode!=0) MessageBox.Show("游戏退出异常，请查看 FrostDock 目录中本次启动的日志。","FrostDock");
                return process.ExitCode;
            }
        } catch(Exception e) {MessageBox.Show(e.Message,"FrostDock");return 1;}
    }
}
