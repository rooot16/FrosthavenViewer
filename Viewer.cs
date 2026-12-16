using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

class Viewer {
    static string last;
    static void Report(string text){
        if(last!=text)Console.WriteLine(text);
        last=text;
    }

    static Process Select(){
        var games=Process.GetProcessesByName("Frosthaven");
        if(games.Length==0)return null;
        if(games.Length==1)return games[0];
        foreach(var game in games)Console.WriteLine("{0}   {1}",game.Id,game.MainWindowTitle);
        Console.Write("请输入要查看的 Frosthaven 进程编号：");
        int id;
        if(Int32.TryParse(Console.ReadLine(),out id))
            foreach(var game in games)if(game.Id==id)return game;
        return null;
    }

    static void Show(string dir){
        string page=Path.Combine(dir,"board.html"),state=Path.Combine(dir,"state.js");
        using(var s=typeof(Viewer).Assembly.GetManifestResourceStream("board.html"))
        using(var f=File.Create(page))s.CopyTo(f);
        File.WriteAllText(state,"");
        Process.Start(new ProcessStartInfo(page){UseShellExecute=true});
        var serializer=new JavaScriptSerializer();
        while(true){
            using(var game=Select()){
                if(game==null){Report("等待本机启动 Frosthaven…");Thread.Sleep(3000);continue;}
                try{
                    Console.WriteLine("游戏进程 {0} · {1}",game.Id,game.MainModule.FileName);
                    using(var battle=new FrostBattle(game)){
                        var art=new Art(Path.GetDirectoryName(game.MainModule.FileName),dir);
                        string previous=null;
                        DateTime pulse=DateTime.MinValue;
                        while(!game.HasExited){
                            object snapshot=null;
                            try{snapshot=battle.Sample(art);}
                            catch(InvalidDataException e){
                                Report("战局读取失败，正在重试。"+e.Message);
                                Thread.Sleep(2000);continue;
                            }
                            if(snapshot==null){
                                Report("未找到有效战局，正在重试。请进入战斗，若持续等待，可能是数据结构已变化。");
                                Thread.Sleep(8000);continue;
                            }
                            string json=serializer.Serialize(snapshot);
                            var now=DateTime.UtcNow;
                            if(previous!=json||now>=pulse){
                                long ms=(now.Ticks-621355968000000000L)/10000;
                                try{
                                    File.WriteAllText(state+".tmp","window.receive("+ms+","+json+");");
                                    File.Replace(state+".tmp",state,null);
                                    previous=json;pulse=now.AddSeconds(5);
                                    Report("正在显示本机战局。关闭此窗口可停止读取。");
                                }catch(IOException){Report("浏览器正在读取快照，稍后重试。");}
                            }
                            Thread.Sleep(1200);
                        }
                    }
                }catch(Exception e){
                    if(!(e is IOException||e is System.ComponentModel.Win32Exception||e is InvalidOperationException||
                         e is ArgumentException||e is IndexOutOfRangeException||e is OverflowException))throw;
                    Report("暂时无法读取战局，3 秒后重新连接。"+e.Message);
                    Thread.Sleep(3000);
                }
            }
        }
    }

    static void Main(){
        Console.OutputEncoding=new UTF8Encoding(false);
        Console.Title="FHViewer";
        Console.WriteLine("FHViewer  |  霜港只读查看器  |  仅本机  |  关闭窗口停止");
        try {
            string dir=Path.Combine(Path.GetTempPath(),"FHViewer-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Show(dir);
        }catch(Exception e){
            Console.WriteLine(e.Message);
            Console.WriteLine("按回车关闭。");Console.ReadLine();
        }
    }
}
