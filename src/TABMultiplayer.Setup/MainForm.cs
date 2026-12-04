using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TABMultiplayer.Setup
{
    // The Setup window: where the game is, what is installed, one big Install button, the progress, and afterwards a
    // button that starts the game through Steam.
    internal sealed class MainForm : Form
    {
        internal enum Start { None, Install, Uninstall }

        private readonly Label _folder = new Label { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label _state = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        private readonly Button _change = new Button { Text = "Change...", AutoSize = true, Anchor = AnchorStyles.Right };
        private readonly Button _install = new Button { Text = "Install", Font = new Font("Segoe UI", 12f, FontStyle.Bold), Dock = DockStyle.Fill };
        private readonly Button _play = new Button { Text = "Start They Are Billions", Font = new Font("Segoe UI", 12f, FontStyle.Bold), Dock = DockStyle.Fill, Visible = false };
        private readonly LinkLabel _uninstall = new LinkLabel { Text = "Uninstall", AutoSize = true };
        private readonly TextBox _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window, Dock = DockStyle.Fill };
        private string _gameDir;
        private readonly Start _start;

        internal MainForm(string gameDir, Start start)
        {
            _gameDir = gameDir ?? Installer.FindGameDir();
            _start = start;
            Text = "TAB Multiplayer Setup";
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(620, 470);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // One column that sizes itself (any display scaling): text rows as tall as their text, the log takes the rest.
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            var title = new Label { Text = "TAB Multiplayer", Font = new Font("Segoe UI", 18f, FontStyle.Bold), AutoSize = true };
            var subtitle = new Label
            {
                Text = "Co-op and versus for They Are Billions, 2-4 players. Setup installs the mod loader the mod needs (once), and the mod.",
                AutoSize = true, MaximumSize = new Size(585, 0), Margin = new Padding(3, 0, 3, 10)
            };
            var folderCaption = new Label { Text = "Game folder:", AutoSize = true };
            var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0) };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            folderRow.Controls.Add(_folder, 0, 0);
            folderRow.Controls.Add(_change, 1, 0);
            var buttons = new Panel { Dock = DockStyle.Fill, Height = 46, Margin = new Padding(3, 4, 3, 8) };
            buttons.Controls.Add(_install);
            buttons.Controls.Add(_play);
            var note = new Label { Text = "After a Steam update of the game, run Setup again.", AutoSize = true, ForeColor = SystemColors.GrayText };
            var bottom = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0), WrapContents = false };
            bottom.Controls.Add(_uninstall);
            bottom.Controls.Add(note);

            foreach (Control c in new Control[] { title, subtitle, folderCaption, folderRow, _state, buttons, _log, bottom })
            {
                table.RowStyles.Add(c == _log ? new RowStyle(SizeType.Percent, 100f) : c == buttons ? new RowStyle(SizeType.Absolute, 58f) : new RowStyle(SizeType.AutoSize));
                table.Controls.Add(c);
            }
            Controls.Add(table);

            _change.Click += (s, e) => ChooseFolder();
            _install.Click += async (s, e) => await Run(false);
            _uninstall.LinkClicked += async (s, e) =>
            {
                if (MessageBox.Show(this, "Put the original game program back and remove TAB Multiplayer?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    await Run(true);
            };
            _play.Click += (s, e) =>
            {
                try { Process.Start("steam://rungameid/" + Installer.SteamAppId); Close(); }
                catch (Exception ex) { MessageBox.Show(this, "Could not start Steam: " + ex.Message, Text); }
            };
            Shown += async (s, e) =>
            {
                ShowState();
                if (_start != Start.None && _gameDir != null) await Run(_start == Start.Uninstall);
            };
        }

        private void ShowState()
        {
            bool found = _gameDir != null && File.Exists(Path.Combine(_gameDir, "TheyAreBillions.exe"));
            _folder.Text = found ? _gameDir : "not found: click Change... and pick the folder with TheyAreBillions.exe";
            _install.Enabled = found;
            _uninstall.Enabled = found;
            if (!found) { _state.Text = ""; return; }
            var installer = new Installer(_gameDir, null);
            string loader = installer.LoaderInstalled() ? "installed" : "not installed yet";
            string mod = installer.WorkshopSubscribed() ? "from your Steam Workshop subscription"
                : installer.ModInstalled() ? "installed" : "not installed yet";
            _state.Text = "Mod loader: " + loader + "\nTAB Multiplayer: " + mod;
            _install.Text = installer.LoaderInstalled() && (installer.ModInstalled() || installer.WorkshopSubscribed()) ? "Repair / update" : "Install";
        }

        private void ChooseFolder()
        {
            using (var dialog = new FolderBrowserDialog { Description = "The They Are Billions folder (it contains TheyAreBillions.exe)", SelectedPath = _gameDir ?? "" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!File.Exists(Path.Combine(dialog.SelectedPath, "TheyAreBillions.exe")))
                {
                    MessageBox.Show(this, "That folder has no TheyAreBillions.exe.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _gameDir = dialog.SelectedPath;
                ShowState();
            }
        }

        private async Task Run(bool uninstall)
        {
            var installer = new Installer(_gameDir, Log);
            if (!installer.CanWrite())
            {
                // Program Files: ask Windows for admin rights once, in a new Setup that carries on by itself.
                Log("The game folder needs administrator rights: Windows will ask for them.");
                if (Program.RestartElevated("--game-dir \"" + _gameDir + "\" " + (uninstall ? "--uninstall" : "--install"))) { Close(); return; }
                Log("Without administrator rights Setup cannot change the game folder.");
                return;
            }
            SetBusy(true);
            try
            {
                if (uninstall) await Task.Run(() => installer.Uninstall());
                else
                {
                    await Task.Run(() => installer.Install(version => (bool)Invoke((Func<bool>)(() =>
                        MessageBox.Show(this, "Your game is version " + version + "; the mod loader is made for " + Installer.GameVersion
                                              + ".\n\nInstall anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes))));
                    Log("");
                    Log("All done! Start the game through Steam as usual; the main menu now has Multiplayer.");
                    Log("If Windows asks whether to let the game through the firewall, allow it (LAN and IP games).");
                    _play.Visible = true;
                    _install.Visible = false;
                }
            }
            catch (Exception ex)
            {
                Log("");
                Log("STOPPED: " + (ex is SetupException ? ex.Message : ex.Message + " (" + ex.GetType().Name + ")"));
            }
            finally
            {
                SetBusy(false);
                ShowState();
            }
        }

        private void SetBusy(bool busy)
        {
            UseWaitCursor = busy;
            _install.Enabled = _change.Enabled = _uninstall.Enabled = !busy;
        }

        private void Log(string line)
        {
            if (InvokeRequired) { BeginInvoke((Action<string>)Log, line); return; }
            _log.AppendText(line + Environment.NewLine);
        }
    }
}
