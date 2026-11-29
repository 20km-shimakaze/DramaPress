using System;
using System.Windows.Forms;
using System.Reflection;
[assembly: AssemblyTitle("剧藏 · DramaPress")]
[assembly: AssemblyDescription("便携视频压缩工具")]
[assembly: AssemblyVersion("1.0.0.0")]
namespace DramaPress
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
        }
    }
}
