using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class TftGui : Form
{
    private static readonly Color Background = Color.FromArgb(17, 22, 31);
    private static readonly Color Surface = Color.FromArgb(29, 39, 54);
    private static readonly Color Ink = Color.FromArgb(248, 241, 226);
    private static readonly Color Muted = Color.FromArgb(180, 193, 208);
    private static readonly Color Gold = Color.FromArgb(255, 207, 126);

    private readonly TextBox name = Input();
    private readonly TextBox postUrl = Input();
    private readonly NumericUpDown port = new NumericUpDown
    {
        Minimum = 1, Maximum = 65535, Value = 8765, Width = 106,
        BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle
    };
    private readonly Label status = Caption("Ready", Gold);
    private readonly Label notice = Caption("", Muted);
    private readonly TextBox snapshot = Input();
    private readonly Button start = ButtonFor("Start live capture", true);
    private readonly Button preview = ButtonFor("Preview screenshot", false);
    private readonly Button stop = ButtonFor("Stop", false);
    private readonly Button open = ButtonFor("Open overlay", false);
    private readonly Button copy = ButtonFor("Copy OBS URL", false);
    private ManualResetEvent stopping;
    private bool closeAfterStop;

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TftGui());
    }

    internal TftGui()
    {
        Text = "TFT Overlay";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 635);
        MinimumSize = new Size(745, 580);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        BackColor = Background;
        ForeColor = Ink;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), ColumnCount = 1, RowCount = 10 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < 9; row++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var heading = Caption("TFT Overlay", Ink);
        heading.Font = new Font("Segoe UI", 24, FontStyle.Bold);
        layout.Controls.Add(heading);
        layout.Controls.Add(status);
        layout.Controls.Add(Labeled("Local display name  (optional)", name));
        layout.Controls.Add(Labeled("Upload URL  (optional)", postUrl));
        layout.Controls.Add(Labeled("OBS localhost port", port));

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top, Margin = new Padding(0, 12, 0, 5) };
        actions.Controls.AddRange(new Control[] { start, preview, stop, open, copy });
        layout.Controls.Add(actions);
        layout.Controls.Add(Caption("OBS Browser Source  ·  360 × 620", Muted));
        notice.MaximumSize = new Size(670, 0);
        layout.Controls.Add(notice);
        layout.Controls.Add(Caption("Latest JSON snapshot", Ink));
        snapshot.Multiline = true;
        snapshot.ReadOnly = true;
        snapshot.ScrollBars = ScrollBars.Vertical;
        snapshot.WordWrap = true;
        snapshot.Dock = DockStyle.Fill;
        snapshot.Font = new Font("Consolas", 10);
        layout.Controls.Add(snapshot);

        start.Click += (sender, args) => BeginSession(null);
        preview.Click += (sender, args) =>
        {
            using (var dialog = new OpenFileDialog { Filter = "TFT screenshots or snapshots|*.png;*.json", CheckFileExists = true })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    BeginSession(dialog.FileName);
        };
        stop.Click += (sender, args) => RequestStop();
        open.Click += (sender, args) => BrowserAction(() => Process.Start(new ProcessStartInfo(OverlayUrl) { UseShellExecute = true }));
        copy.Click += (sender, args) => BrowserAction(() =>
        {
            Clipboard.SetText(OverlayUrl);
            notice.Text = "Copied " + OverlayUrl;
        });
        FormClosing += (sender, args) =>
        {
            if (stopping == null)
                return;
            args.Cancel = true;
            closeAfterStop = true;
            RequestStop();
        };
        UpdateControls(false, false);
    }

    private string OverlayUrl { get { return "http://127.0.0.1:" + port.Value + "/"; } }

    internal async void BeginSession(string previewPath)
    {
        if (stopping != null)
            return;

        Uri endpoint = null;
        if (previewPath == null && postUrl.Text.Trim().Length > 0 &&
            (!Uri.TryCreate(postUrl.Text.Trim(), UriKind.Absolute, out endpoint) ||
             (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps) ||
             endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0))
        {
            notice.Text = "Enter an HTTP or HTTPS URL without credentials or a fragment.";
            postUrl.Focus();
            return;
        }

        string playerName = name.Text.Trim();
        int overlayPort = (int)port.Value;
        var stopSignal = new ManualResetEvent(false);
        stopping = stopSignal;
        notice.Text = "";
        snapshot.Clear();
        status.Text = "Starting…";
        UpdateControls(true, false);
        bool failed = false;
        try
        {
            await Task.Run(() =>
            {
                using (var overlay = new TftOverlayServer(overlayPort))
                {
                    if (previewPath == null)
                    {
                        TftScreenshot.WithOcr(ModelDirectory(), recognize =>
                        {
                            OnUi(() =>
                            {
                                status.Text = "Waiting for a foreground TFT match";
                                UpdateControls(true, true);
                            });
                            using (var publisher = new TftSnapshotPublisher(endpoint, overlay,
                                json => OnUi(() => ShowSnapshot(json, "Live capture")), Report))
                                TftLiveCapture.Run(recognize, playerName.Length > 0 ? playerName : null, publisher, stopSignal);
                        });
                    }
                    else
                    {
                        string json = null;
                        if (string.Equals(Path.GetExtension(previewPath), ".json", StringComparison.OrdinalIgnoreCase))
                            json = File.ReadAllText(previewPath);
                        else
                            TftScreenshot.WithOcr(ModelDirectory(), recognize => json = TftScreenshot.ReadScreenshot(previewPath, recognize));

                        var parsed = json == null ? null : new JavaScriptSerializer().DeserializeObject(json) as System.Collections.Generic.Dictionary<string, object>;
                        if (parsed == null || !parsed.ContainsKey("players"))
                            throw new InvalidDataException("No TFT standings were found in this file.");

                        overlay.SetSnapshot(json);
                        OnUi(() =>
                        {
                            ShowSnapshot(json, "Screenshot preview");
                            UpdateControls(true, true);
                        });
                        stopSignal.WaitOne();
                    }
                }
            });
        }
        catch (Exception error)
        {
            failed = true;
            status.Text = "Could not run the overlay";
            notice.Text = error.Message;
        }
        finally
        {
            stopping = null;
            stopSignal.Dispose();
            UpdateControls(false, false);
            if (!failed) status.Text = "Ready";
            if (closeAfterStop) Close();
        }
    }

    private static string ModelDirectory()
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tessdata");
        if (!File.Exists(Path.Combine(folder, "eng.traineddata")) || !File.Exists(Path.Combine(folder, "vie.traineddata")))
            throw new DirectoryNotFoundException("Keep the bundled tessdata folder beside TftOverlay.exe.");
        return folder;
    }

    private void ShowSnapshot(string json, string mode)
    {
        snapshot.Text = json;
        status.Text = mode;
    }

    private void Report(string message)
    {
        OnUi(() => notice.Text = message);
    }

    private void OnUi(Action action)
    {
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke((Action)(() =>
            {
                if (stopping != null && !stopping.WaitOne(0))
                    action();
            }));
    }

    private void RequestStop()
    {
        if (stopping == null)
            return;
        stopping.Set();
        status.Text = "Stopping…";
        stop.Enabled = open.Enabled = copy.Enabled = false;
    }

    private void UpdateControls(bool running, bool overlayReady)
    {
        name.Enabled = postUrl.Enabled = port.Enabled = start.Enabled = preview.Enabled = !running;
        stop.Enabled = running;
        open.Enabled = copy.Enabled = overlayReady;
    }

    private void BrowserAction(Action action)
    {
        try { action(); }
        catch (Exception error) { notice.Text = error.Message; }
    }

    private static Control Labeled(string text, Control input)
    {
        var group = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 7, 0, 0) };
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        group.Controls.Add(Caption(text, Muted));
        input.AccessibleName = text;
        input.Margin = new Padding(0, 3, 0, 0);
        if (input is TextBox) input.Dock = DockStyle.Top;
        group.Controls.Add(input);
        return group;
    }

    private static Label Caption(string text, Color color)
    {
        return new Label { Text = text, AutoSize = true, ForeColor = color, Margin = new Padding(0, 3, 0, 0) };
    }

    private static TextBox Input()
    {
        return new TextBox { BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle };
    }

    private static Button ButtonFor(string text, bool primary)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Gold : Surface, ForeColor = primary ? Background : Ink,
            Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 0, 6, 5), Height = 37
        };
        button.FlatAppearance.BorderSize = 0;
        if (primary)
            button.EnabledChanged += (sender, args) => button.BackColor = button.Enabled ? Gold : Surface;
        return button;
    }
}
