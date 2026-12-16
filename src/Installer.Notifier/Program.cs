using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;

namespace Installer.Notifier
{
    /// <summary>Shows at most one corner box from thong-bao.json (written by the background run) and exits. Any error: exit 0, no dialog.</summary>
    public static class Program
    {
        static readonly string Common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller");
        static readonly string DayFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecureInstaller", "thong-bao-ngay.txt");
        const string DayFormat = "yyyy-MM-dd";

        // A server-made id is a plain token; anything that is not one gets no mark file.
        static string Mark(string id, string ext) =>
            string.IsNullOrEmpty(id) || id != Path.GetFileName(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                ? null : Path.Combine(Common, NoticePick.MarksDir, id + ext);

        static bool Has(string id, string ext) { var p = Mark(id, ext); return p != null && File.Exists(p); }

        static void Write(string id, string ext)
        {
            try { var p = Mark(id, ext); if (p == null) return; Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[0]); }
            catch (Exception) { }
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                var json = File.ReadAllText(Path.Combine(Common, NoticePick.FileName));
                var today = DateTime.Today;
                DateTime last;
                DateTime? lastDay = null;
                try { if (DateTime.TryParseExact(File.ReadAllText(DayFile).Trim(), DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out last)) lastDay = last; }
                catch (Exception) { }
                var pick = NoticePick.Choose(json, id => Has(id, NoticePick.ReadExt), id => Has(id, NoticePick.ShownExt) || Has(id, NoticePick.ReadExt), today, lastDay);
                if (pick == null) return 0;

                var exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SecureInstaller.exe");
                if (!File.Exists(exe)) return 0;

                if (pick.Kind == Kind.Updates)
                {
                    try { Directory.CreateDirectory(Path.GetDirectoryName(DayFile)); File.WriteAllText(DayFile, today.ToString(DayFormat, CultureInfo.InvariantCulture)); }
                    catch (Exception) { }
                }
                else if (pick.Kind == Kind.Normal) Write(pick.NoticeId, NoticePick.ShownExt);

                var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
                CornerWindow win = null;
                Action later = () => win.Close();
                Action open = () =>
                {
                    // a cancelled UAC throws: the notice then stays unread
                    try
                    {
                        Process.Start(new ProcessStartInfo(exe, pick.Kind == Kind.Updates ? "" : "--thong-bao") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                        if (pick.Kind != Kind.Updates) Write(pick.NoticeId, NoticePick.ReadExt);
                    }
                    catch (Exception) { }
                    win.Close();
                };
                win = new CornerWindow(pick, open, later);
                app.Run(win);
            }
            catch (Exception) { }
            return 0;
        }
    }
}
