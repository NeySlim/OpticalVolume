// Fenêtre principale (9.6). Construite en code, sans concepteur ni .resx.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace OpticalVolume
{
    sealed class MainForm : Form
    {
        readonly OvContext m_ctx;
        readonly bool m_elevated;
        List<EndpointInfo> m_all = new List<EndpointInfo>();

        readonly ListView m_list;
        readonly CheckBox m_showAbsent;
        readonly Label m_details;
        readonly Button m_install, m_remove, m_restart, m_refresh, m_uninstall, m_saveRescue, m_close;
        Font m_boldFont;

        public MainForm(OvContext ctx)
        {
            m_ctx = ctx;
            m_elevated = Elevation.IsElevated();

            Text = Texts.WindowTitle + (ctx.Simulated ? Texts.SimulationTitleSuffix : "");
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(980, 600);
            MinimumSize = new Size(720, 460);

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(10);
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Label header = new Label();
            header.Text = Texts.Header;
            header.AutoSize = true;
            header.Dock = DockStyle.Fill;
            header.Margin = new Padding(0, 0, 0, 8);
            layout.Controls.Add(header, 0, 0);

            m_list = new ListView();
            m_list.Dock = DockStyle.Fill;
            m_list.View = View.Details;
            m_list.FullRowSelect = true;
            m_list.MultiSelect = false;
            m_list.HideSelection = false;
            m_list.Columns.Add(Texts.ColumnEndpoint, 170);
            m_list.Columns.Add(Texts.ColumnDevice, 220);
            m_list.Columns.Add(Texts.ColumnState, 90);
            m_list.Columns.Add(Texts.ColumnHardwareVolume, 130);
            m_list.Columns.Add(Texts.ColumnModule, 250);
            m_list.SelectedIndexChanged += delegate { UpdateDetails(); };
            layout.Controls.Add(m_list, 0, 1);

            m_showAbsent = new CheckBox();
            m_showAbsent.Text = Texts.ShowAbsent;
            m_showAbsent.AutoSize = true;
            m_showAbsent.Checked = false;
            m_showAbsent.CheckedChanged += delegate { FillList(); };
            layout.Controls.Add(m_showAbsent, 0, 2);

            GroupBox details = new GroupBox();
            details.Text = Texts.DetailsTitle;
            details.Dock = DockStyle.Fill;
            details.AutoSize = true;
            details.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            details.Padding = new Padding(8);
            m_details = new Label();
            m_details.Dock = DockStyle.Fill;
            m_details.AutoSize = true;
            m_details.MinimumSize = new Size(0, 90);
            details.Controls.Add(m_details);
            layout.Controls.Add(details, 0, 3);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.WrapContents = true;
            buttons.Margin = new Padding(0, 8, 0, 0);
            m_install = AddButton(buttons, Texts.ButtonInstall, OnInstall);
            m_remove = AddButton(buttons, Texts.ButtonRemove, OnRemove);
            m_restart = AddButton(buttons, Texts.ButtonRestartAudio, OnRestartAudio);
            m_refresh = AddButton(buttons, Texts.ButtonRefresh, delegate { Reload(); });
            m_uninstall = AddButton(buttons, Texts.ButtonUninstall, OnUninstall);
            m_saveRescue = AddButton(buttons, Texts.ButtonSaveRescue, OnSaveRescue);
            m_close = AddButton(buttons, Texts.ButtonClose, delegate { Close(); });
            layout.Controls.Add(buttons, 0, 4);

            Controls.Add(layout);
            CancelButton = m_close;

            Load += delegate
            {
                SetShield(m_install);
                SetShield(m_remove);
                SetShield(m_restart);
                SetShield(m_uninstall);
                Reload();
            };
        }

        static Button AddButton(FlowLayoutPanel panel, string text, EventHandler onClick)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.FlatStyle = FlatStyle.System; // requis pour le bouclier UAC
            b.Padding = new Padding(4, 2, 4, 2);
            b.Click += onClick;
            panel.Controls.Add(b);
            return b;
        }

        void SetShield(Button b)
        {
            if (m_ctx.Simulated || m_elevated) return;
            NativeMethods.SendMessage(b.Handle, NativeMethods.BCM_SETSHIELD, IntPtr.Zero, new IntPtr(1));
        }

        // ------------------------------------------------------------ données

        void Reload()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                m_all = Endpoints.Load(m_ctx);
            }
            catch (Exception ex)
            {
                m_all = new List<EndpointInfo>();
                Journal.Write("énumération des sorties impossible : " + ex.ToString());
                ShowError(ExitCodes.Unexpected, ex.Message);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            FillList();
        }

        static bool IsShownByDefault(EndpointInfo e)
        {
            return e.State == CoreAudio.DEVICE_STATE_ACTIVE || e.State == CoreAudio.DEVICE_STATE_UNPLUGGED;
        }

        void FillList()
        {
            string selected = SelectedGuid();
            if (m_boldFont == null) m_boldFont = new Font(m_list.Font, FontStyle.Bold);
            m_list.BeginUpdate();
            m_list.Items.Clear();
            int shown = 0;
            List<string> diag = new List<string>();
            foreach (EndpointInfo e in m_all)
            {
                if (!m_showAbsent.Checked && !IsShownByDefault(e)) continue;
                ListViewItem item = new ListViewItem(e.Name ?? e.Guid);
                item.SubItems.Add(e.DeviceDesc ?? "");
                item.SubItems.Add(StateText(e.State));
                item.SubItems.Add(HardwareText(e));
                item.SubItems.Add(ModuleText(e));
                item.Tag = e;
                if (e.HardwareVolume) item.Font = m_boldFont;
                m_list.Items.Add(item);
                if (e.Guid == selected) item.Selected = true;
                shown++;
                diag.Add((e.Name ?? "?") + " / " + (e.DeviceDesc ?? "?") + " " + e.Guid + " [" + StateText(e.State) + ", " + HardwareText(e) + ", " + ModuleText(e) + "]");
            }
            m_list.EndUpdate();
            Journal.Write(m_all.Count + " sortie(s) détectée(s), " + shown + " affichée(s) : " + string.Join(" ; ", diag.ToArray()));
            UpdateDetails();
        }

        EndpointInfo Selected()
        {
            if (m_list.SelectedItems.Count == 0) return null;
            return m_list.SelectedItems[0].Tag as EndpointInfo;
        }

        string SelectedGuid()
        {
            EndpointInfo e = Selected();
            return e == null ? null : e.Guid;
        }

        static string StateText(int state)
        {
            switch (state)
            {
                case CoreAudio.DEVICE_STATE_ACTIVE: return Texts.StateActive;
                case CoreAudio.DEVICE_STATE_DISABLED: return Texts.StateDisabled;
                case CoreAudio.DEVICE_STATE_UNPLUGGED: return Texts.StateUnplugged;
                default: return Texts.StateAbsent;
            }
        }

        static string FormatDb(float db)
        {
            return db.ToString("0.#", CultureInfo.CurrentCulture);
        }

        static string HardwareText(EndpointInfo e)
        {
            if (!e.HardwareVolumeKnown) return Texts.HardwareUnknown;
            if (!e.Audio.HardwareVolume) return Texts.HardwareNo;
            return string.Format(Texts.HardwareYesFormat, FormatDb(e.Audio.MinDb), FormatDb(e.Audio.MaxDb));
        }

        string ModuleText(EndpointInfo e)
        {
            if (e.Installed) return e.Active ? Texts.ModuleInstalledActive : Texts.ModuleInstalledInactive;
            if (e.Occupied) return string.Format(Texts.ModuleSlotOccupiedFormat, Endpoints.ApoName(m_ctx, e.FxEndpoint));
            return Texts.ModuleNotInstalled;
        }

        string EffectName(string clsid)
        {
            return string.IsNullOrEmpty(clsid) ? Texts.EffectNone : Endpoints.ApoName(m_ctx, clsid);
        }

        static string SourceText(string source)
        {
            switch (source)
            {
                case "notification2":
                case "notification1": return Texts.SourceNotification;
                case "initialRead": return Texts.SourceInitialRead;
                case "callback": return Texts.SourceCallback;
                case "fallback": return Texts.SourceFallback;
                default: return Texts.SourceNone;
            }
        }

        void UpdateDetails()
        {
            EndpointInfo e = Selected();
            m_install.Enabled = e != null && e.HasFxKey && !e.Installed;
            m_remove.Enabled = e != null && e.Installed;
            if (e == null)
            {
                m_details.Text = Texts.DetailsNone;
                return;
            }
            List<string> lines = new List<string>();
            lines.Add(string.Format(Texts.DetailsIdFormat, e.Id));
            lines.Add(string.Format(Texts.DetailsEffectsFormat, EffectName(e.FxStream), EffectName(e.FxMode), EffectName(e.FxEndpoint)));
            lines.Add(e.EnhancementsDisabled ? Texts.DetailsEnhancementsOff : Texts.DetailsEnhancementsOn);
            if (!e.Installed)
                lines.Add(Texts.DetailsModuleNotInstalled);
            else if (e.Active)
            {
                string since = e.Status.LoadedUtc == DateTime.MinValue ? "?"
                    : e.Status.LoadedUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
                lines.Add(string.Format(Texts.DetailsModuleLoadedFormat, since, SourceText(e.Status.VolumeSource)));
            }
            else
                lines.Add(Texts.DetailsModuleNotLoaded);
            if (e.Audio != null && e.Audio.LevelKnown)
                lines.Add(e.Audio.Muted ? Texts.DetailsVolumeMuted : string.Format(Texts.DetailsVolumeFormat, FormatDb(e.Audio.MasterDb)));
            else
                lines.Add(Texts.DetailsVolumeUnknown);
            m_details.Text = string.Join("\r\n", lines.ToArray());
        }

        // ------------------------------------------------------------ actions

        void ShowError(int code, string message)
        {
            MessageBox.Show(this, string.Format(Texts.DialogErrorFormat, code, message), Texts.WindowTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        void ShowInfo(string text)
        {
            MessageBox.Show(this, text, Texts.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void ShowWarning(string text)
        {
            MessageBox.Show(this, text, Texts.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        bool AskYesNo(string text)
        {
            return MessageBox.Show(this, text, Texts.WindowTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // Lance un verbe dans un processus élevé, interface désactivée pendant l'attente.
        void RunPrivileged(string[] verbArgs, Action<int> onSuccess)
        {
            Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                Elevation.RunAsync(this, m_ctx, verbArgs, delegate(int code)
                {
                    Enabled = true;
                    Cursor = Cursors.Default;
                    if (code == -1) ShowInfo(Texts.DialogCancelled);
                    else if (code != ExitCodes.Success) ShowError(code, Texts.ErrorForCode(code));
                    else if (onSuccess != null) onSuccess(code);
                    Reload();
                });
            }
            catch (Exception ex)
            {
                Enabled = true;
                Cursor = Cursors.Default;
                Journal.Write("lancement impossible : " + ex.Message);
                ShowError(ExitCodes.Unexpected, ex.Message);
            }
        }

        void OfferAudioRestart(string question)
        {
            if (AskYesNo(question))
                RunPrivileged(new string[] { "/restart-audio" }, delegate { ShowInfo(Texts.DialogAudioRestarted); });
        }

        void OnInstall(object sender, EventArgs args)
        {
            EndpointInfo e = Selected();
            if (e == null) return;

            if (e.HasCompositeEndpoint)
            {
                ShowWarning(Texts.DialogComposite);
                return;
            }
            if (e.HardwareVolumeKnown && !e.Audio.HardwareVolume && !AskYesNo(Texts.DialogNoHardwareVolume)) return;
            if (e.PrototypeDetected) ShowWarning(Texts.DialogPrototype);
            if (e.EnhancementsDisabled) ShowWarning(string.Format(Texts.DialogEnhancementsOffFormat, e.Name ?? e.Guid));

            List<EndpointInfo> targets = new List<EndpointInfo>();
            targets.Add(e);
            List<EndpointInfo> others = Endpoints.SameAdapterOthers(m_all, e);
            if (others.Count > 0 && AskYesNo(string.Format(Texts.DialogSameAdapterFormat, others.Count)))
            {
                foreach (EndpointInfo o in others)
                {
                    if (o.HasCompositeEndpoint) continue; // refusée de toute façon (code 3)
                    targets.Add(o);
                }
            }

            bool replace = false;
            foreach (EndpointInfo t in targets)
            {
                if (!t.Occupied) continue;
                if (!AskYesNo(string.Format(Texts.DialogSlotOccupiedFormat, Endpoints.ApoName(m_ctx, t.FxEndpoint)))) return;
                replace = true;
                break;
            }

            List<string> cmd = new List<string>();
            cmd.Add("/install");
            foreach (EndpointInfo t in targets) cmd.Add(t.Guid);
            if (replace) cmd.Add("/replace");
            string name = e.Name ?? e.Guid;
            RunPrivileged(cmd.ToArray(), delegate { OfferAudioRestart(string.Format(Texts.DialogInstalledFormat, name)); });
        }

        void OnRemove(object sender, EventArgs args)
        {
            EndpointInfo e = Selected();
            if (e == null) return;
            string name = e.Name ?? e.Guid;
            RunPrivileged(new string[] { "/remove", e.Guid }, delegate { OfferAudioRestart(string.Format(Texts.DialogRemovedFormat, name)); });
        }

        void OnRestartAudio(object sender, EventArgs args)
        {
            RunPrivileged(new string[] { "/restart-audio" }, delegate { ShowInfo(Texts.DialogAudioRestarted); });
        }

        void OnUninstall(object sender, EventArgs args)
        {
            if (!AskYesNo(Texts.DialogUninstall)) return;
            RunPrivileged(new string[] { "/uninstall", "/quiet" }, delegate { ShowInfo(Texts.DialogUninstalled); });
        }

        void OnSaveRescue(object sender, EventArgs args)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = Texts.DialogRescueFolder;
                dlg.ShowNewFolderButton = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllBytes(Path.Combine(dlg.SelectedPath, RegistryNames.RescuePs1), Installer.ReadResource(RegistryNames.ResourcePs1));
                    File.WriteAllBytes(Path.Combine(dlg.SelectedPath, RegistryNames.RescueCmd), Installer.ReadResource(RegistryNames.ResourceCmd));
                    ShowInfo(string.Format(Texts.DialogRescueSavedFormat, dlg.SelectedPath));
                }
                catch (Exception ex)
                {
                    ShowError(ExitCodes.Unexpected, ex.Message);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && m_boldFont != null) m_boldFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
