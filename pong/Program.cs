using System;
using System.Windows.Forms;

namespace pong
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new GameFormClean());   // ← 반드시 이 폼
        }
    }
}
 