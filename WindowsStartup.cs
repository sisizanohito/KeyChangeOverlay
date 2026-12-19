using System;
using System.IO;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

static class WindowsStartup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "KeyChangeOverlay";

    public static void Attach(Forms.ContextMenuStrip menu)
    {
        var item = new Forms.ToolStripMenuItem("Windows サインイン時に自動起動");
        menu.Items.Add(item);
        string exe = Path.Combine(AppContext.BaseDirectory, Name + ".exe");
        string command = $"\"{exe}\" --startup";

        bool Registered()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(Name) as string, command, StringComparison.OrdinalIgnoreCase);
        }

        menu.Opening += (_, _) =>
        {
            try
            {
                item.Checked = Registered();
                item.Enabled = true;
            }
            catch (Exception)
            {
                item.Checked = false;
                item.Enabled = false;
            }
        };
        item.Click += (_, _) =>
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (item.Checked)
                {
                    if (Registered()) key.DeleteValue(Name, false);
                }
                else
                {
                    if (!File.Exists(exe)) throw new FileNotFoundException(exe);
                    key.SetValue(Name, command);
                }
                item.Checked = Registered();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"自動起動の設定を変更できませんでした。\n{ex.Message}", Name);
            }
        };
    }
}
