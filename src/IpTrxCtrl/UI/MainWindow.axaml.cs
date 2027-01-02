using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using IpTrxCtrl.Audio;
using IpTrxCtrl.Core;
using IpTrxCtrl.Net;
using IpTrxCtrl.Platform;
using IpTrxCtrl.Rig;

namespace IpTrxCtrl.UI
{
    public partial class MainWindow : Window
    {
        private static readonly string[] Modes = { "USB", "LSB", "CW", "CWR", "FM", "AM", "PKTUSB", "PKTLSB", "PKTFM", "RTTY" };
        private static readonly int[] CwWidths = { 50, 75, 100, 150, 200 };
        private static readonly int[] CwFilters = { 1200, 2400, 2700, 3000, 3600 };

        private readonly AppSettings _s;
        private readonly Node _node;
        private readonly GlobalHotkeys _hotkeys = new();
        private IpTrxCtrl.Platform.SerialInput? _serialIn;
        private LogWindow? _logWindow;
        private IpTrxCtrl.Audio.PaddleKeyer? _paddle;   // tasto CW USB (VBand, Vail) e MIDI, dalla 0.3.6
        private IpTrxCtrl.Platform.MidiInput? _midi;
        private readonly DispatcherTimer _uiTimer, _wfTimer;
        private RigTelemetry _tel = new();
        private bool _loading = true;
        private bool _manualPtt;
        private int _blinkTick;
        private bool _swrAlarm, _swrAlarmShown, _swrBlockSeen;
        private Window? _swrWindow;
        private bool _cwLayout;
        private volatile bool _cwActive;

        // tasti F
        private readonly Button[] _fButtons = new Button[8];
        private readonly TextBlock[] _fNames = new TextBlock[8];
        private readonly Dictionary<int, (string key, short[] clip)> _clips = new();

        // split e potenza (modifiche in attesa di invio)
        private double _offsetKhz;
        private DateTime _offsetEditedAt = DateTime.MinValue;
        // sintonia con la rotella sulle cifre della QRG (VFO A e VFO B)
        private readonly DispatcherTimer _qrgTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
        private long _qrgPendingA, _qrgPendingB, _qrgSentA, _qrgSentB;
        private DateTime _qrgWheelAtA = DateTime.MinValue, _qrgWheelAtB = DateTime.MinValue;
        private double _qrgWheelAcc;
        private static readonly TimeSpan QrgHold = TimeSpan.FromSeconds(1.5);
        private double? _powerPending;
        private DateTime _powerPendingAt, _powerSentAt = DateTime.MinValue;
        private float? _devVolPendingIn, _devVolPendingOut;
        private DateTime _devVolAt;
        private DateTime _devUserAt = DateTime.MinValue;

        // CW
        private readonly Spectrum _spectrum = new();
        private readonly CwDecoder _decoder;
        private readonly StringBuilder _decoded = new();
        private readonly object _decLock = new();
        private readonly List<CwDecoder> _extraDecoders = new();
        private readonly List<DecodeWindow> _decodeWindows = new();
        private bool _pitchFromRadioDone;

        public MainWindow() : this(AppSettings.Load()) { }

        public MainWindow(AppSettings s)
        {
            InitializeComponent();
            // 0.6.0: testo decodificato e nominativi non si traducono mai
            Lang.NonTradurre(TxtDecoded); Lang.NonTradurre(TxtPeerCall);
            _s = s;
            _node = new Node(s);
            _decoder = new CwDecoder(s.CwPitch, s.CwDecodeWidth) { ThresholdFactor = ThresholdOf(s.CwThreshold), FixedWpm = s.CwRxWpm, Neural = s.CwNeural };
            _decoder.Text += t => { lock (_decLock) { _decoded.Append(t); if (_decoded.Length > 400) _decoded.Remove(0, _decoded.Length - 400); } };
            _spectrum.Row += row => Wf.Push(row);

            BuildCombos();
            BuildFKeys();
            LoadControls();
            HookEvents();
            BuildExtras();
            InitAdopted();

            _node.StatsChanged += () => Dispatcher.UIThread.Post(RefreshStats);
            _node.TelemetryChanged += t => Dispatcher.UIThread.Post(() => { _tel = t; RefreshRadio(); });
            _node.DeviceStateChanged += d => Dispatcher.UIThread.Post(() => RefreshDevices(d));
            _node.FallbackCodeChanged += code => Dispatcher.UIThread.Post(() => ShowServerFallback(code));
            _node.NeedFallbackCode += need => Dispatcher.UIThread.Post(() => PanelFallbackClient.IsVisible = need && _s.Role == NodeRole.Client);
            _node.Notice += msg => Dispatcher.UIThread.Post(() => { TxtNotice.Text = msg; TxtNotice.IsVisible = true; });
            _node.SwapRequested += answer => Dispatcher.UIThread.Post(() => AskSwap(answer));
            _node.RoleChanged += () => Dispatcher.UIThread.Post(OnRoleChanged);
            _node.PortsFailed += reason => Dispatcher.UIThread.Post(() => ShowPortsFailed(reason));
            _node.Upnp.Changed += () => Dispatcher.UIThread.Post(OnUpnpChanged);
            _node.VersionWarning += (text, ok) => Dispatcher.UIThread.Post(() => ShowVersionWarning(text, ok));
            ChipUpnp.PointerPressed += (_, _) => ShowUpnpPopup(true);
            PbSwr.PointerPressed += (_, _) => { if (_tel.TxBlocked) ShowSwrBlocked(); };
            TxtSwr.PointerPressed += (_, _) => { if (_tel.TxBlocked) ShowSwrBlocked(); };
            _node.PortsUnreachable += text => Dispatcher.UIThread.Post(() => ShowPortsUnreachable(text));
            _node.LocalPttChanged += on => Dispatcher.UIThread.Post(() => ShowPttState(on));
            _node.Audio.Keyer.Changed += () => Dispatcher.UIThread.Post(RefreshKeyerStatus);
            _node.Audio.RxSamples += OnRxSamples;
            _hotkeys.Pressed += i => Dispatcher.UIThread.Post(() => FKey(i));

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _uiTimer.Tick += (_, _) => OnUiTick();
            _uiTimer.Start();
            // la cascata CW scorre a 62,5 righe al secondo: ridisegno ogni 40 ms per un movimento continuo
            _wfTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _wfTimer.Tick += (_, _) => { if (_cwActive) Wf.Flush(); if (_panShown) PanView.Flush(); };
            _wfTimer.Start();

            Opened += OnOpened;
            Closing += (_, _) => OnClosingWindow();
            Deactivated += (_, _) => { if (_manualPtt) SetManualPtt(false); _paddle?.ReleaseAll(); };
            AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
            AddHandler(KeyUpEvent, OnKeyUpTunnel, RoutingStrategies.Tunnel);
        }

        private static double ThresholdOf(int v) => 0.25 + Math.Clamp(v, 0, 100) / 200.0;

        private void OnOpened(object? sender, EventArgs e)
        {
            _node.Start();
            if (_s.Role == NodeRole.Client) _hotkeys.Start();
            StartSerialInput();
            StartPaddle();
            StartWinKeyer();
            ApplyRoleTexts();
            RefreshStats();
            RefreshRadio();
            if (!string.IsNullOrEmpty(_node.Audio.LastError)) { TxtNotice.Text = _node.Audio.LastError; TxtNotice.IsVisible = true; }
            if (!_node.IsPaired) ShowPairing();
            CheckUpdatesAsync();
        }

        private void OnClosingWindow()
        {
            _uiTimer.Stop();
            _wfTimer.Stop();
            foreach (var w in _decodeWindows.ToList()) w.Close();
            _hotkeys.Dispose();
            _serialIn?.Dispose();
            _midi?.Dispose(); _paddle?.Dispose(); _winkeyer?.Dispose(); _kenwoodCat?.Dispose(); _rotorUdp?.Dispose(); _node.Recorder.Stop();
            _node.Dispose();
            _s.Save();
        }

        private bool _fillingServers;

        /// <summary>Elenco dei server abbinati, con quello in uso selezionato.</summary>
        private void FillServers()
        {
            _fillingServers = true;
            var list = _node.Servers.OrderByDescending(x => x.LastUsed).ToList();
            CmbServer.ItemsSource = list;
            CmbServer.SelectedItem = list.FirstOrDefault(x => x.Id == _node.ActiveServer?.Id);
            CmbServer.PlaceholderText = list.Count == 0 ? "nessun server abbinato" : "";
            _fillingServers = false;
        }

        /// <summary>Scelta di un altro server: chiude il collegamento in corso e si collega a quello.</summary>
        private async System.Threading.Tasks.Task OnServerPicked()
        {
            if (_fillingServers || CmbServer.SelectedItem is not ServerEntry e) return;
            var cur = _node.ActiveServer;
            if (cur != null && cur.Id == e.Id) return;
            if (cur != null && _node.Stats.Connected
                && !await Dialogs.YesNo(this, $"Mi scollego da «{cur.Name}» e mi collego a «{e.Name}»?"))
            {
                FillServers();
                return;
            }
            if (!_node.SwitchServer(e.Id)) FillServers();
        }

        private async void ShowPairing()
        {
            var w = new PairingWindow(_node, _s);
            await w.ShowDialog(this);
            ApplyRoleTexts();
        }

        // ================================================================= costruzione

        private void BuildCombos()
        {
            CmbTheme.ItemsSource = Themes.All.Select(t => t.Name).ToList();
            CmbTheme.SelectedIndex = Math.Max(0, Themes.All.FindIndex(t => t.Key == _s.Theme));
            CmbMode.ItemsSource = Modes;
            CmbPttMethod.ItemsSource = new[] { "CAT via rigctld", "Porta seriale – RTS", "Porta seriale – DTR", "VOX (nessun comando)", "TCI (WebSocket)" };
            CmbPttCom.ItemsSource = new[] { "(stessa porta del CAT)" }.Concat(Hamlib.SerialPorts()).ToList();
            CmbCwMethod.ItemsSource = new[] { "CAT (keyer della radio, send_morse)", "Tasto su linea DTR", "Tasto su linea RTS" };
            CmbCwCom.ItemsSource = new[] { "(stessa porta del PTT)" }.Concat(Hamlib.SerialPorts()).ToList();
            CmbFilter.ItemsSource = Dsp.FilterNames;
            CmbComp.ItemsSource = new[] { "Compressore off" }.Concat(Enumerable.Range(3, 11).Select(d => $"Compressore {d} dB")).ToList();
            CmbCwWidth.ItemsSource = CwWidths.Select(w => $"{w} Hz").ToList();
            CmbCwEngine.ItemsSource = new[] { "DeepCW (rete neurale)", "Classico" };
            CmbWfPalette.ItemsSource = WaterfallPalettes.Names;
            CmbCwRxSpeed.ItemsSource = new[] { "Auto" }.Concat(Enumerable.Range(1, 12).Select(i => $"{i * 5} WPM")).ToList();
            CmbCwTxSpeed.ItemsSource = Enumerable.Range(5, 56).Select(w => $"{w} WPM").ToList();
            CmbCwFilter.ItemsSource = CwFilters.Select(w => $"{w} Hz").ToList();
        }

        private void BuildFKeys()
        {
            for (int i = 0; i < 8; i++)
            {
                int idx = i;
                var name = new TextBlock { FontSize = 11, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var b = new Button
                {
                    Height = 58,
                    Margin = new Thickness(0, 0, 6, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children = { new TextBlock { Text = $"F{i + 1}", FontSize = 16, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center }, name }
                    }
                };
                b.Click += (_, _) => FKey(idx);
                _fButtons[i] = b;
                _fNames[i] = name;
                PanelFKeys.Children.Add(b);
            }
        }

        private void LoadControls()
        {
            _loading = true;
            SldRx.Value = _s.RxVolume; SldRxCompact.Value = _s.RxVolume;
            SldTx.Value = _s.TxVolume;
            TxtRxBoost.Text = _s.RxBoost.ToString(CultureInfo.InvariantCulture);
            TxtRxBoostCompact.Text = TxtRxBoost.Text;
            TxtTxBoost.Text = _s.TxBoost.ToString(CultureInfo.InvariantCulture);
            ChkSpace.IsChecked = _s.PttWithSpace;
            CmbPttMethod.SelectedIndex = (int)_s.PttMethod;
            CmbPttCom.SelectedItem = string.IsNullOrEmpty(_s.PttCom) ? "(stessa porta del CAT)" : _s.PttCom;
            if (CmbPttCom.SelectedIndex < 0) CmbPttCom.SelectedIndex = 0;
            TxtTciHost.Text = _s.TciHost;
            TxtTciPort.Text = _s.TciPort.ToString(CultureInfo.InvariantCulture);
            TxtPttDelay.Text = _s.PttDelayMs.ToString(CultureInfo.InvariantCulture);
            CmbCwMethod.SelectedIndex = (int)_s.CwMethod;
            CmbCwCom.SelectedItem = string.IsNullOrEmpty(_s.CwCom) ? "(stessa porta del PTT)" : _s.CwCom;
            if (CmbCwCom.SelectedIndex < 0) CmbCwCom.SelectedIndex = 0;
            SldKeyerVol.Value = _s.KeyerVolume;
            CmbFilter.SelectedIndex = Math.Clamp(_s.KeyerFilter, 0, 3);
            CmbComp.SelectedIndex = _s.KeyerCompDb <= 0 ? 0 : Math.Clamp(_s.KeyerCompDb - 2, 1, 11);
            TxtPitch.Text = _s.CwPitch.ToString(CultureInfo.InvariantCulture);
            CmbCwWidth.SelectedIndex = Math.Max(0, Array.IndexOf(CwWidths, _s.CwDecodeWidth));
            CmbCwRxSpeed.SelectedIndex = _s.CwRxWpm <= 0 ? 0 : Math.Clamp(_s.CwRxWpm / 5, 1, 12);
            CmbCwTxSpeed.SelectedIndex = Math.Clamp(_s.CwSpeedWpm - 5, 0, 55);
            SldThreshold.Value = _s.CwThreshold;
            ChkWideFilter.IsChecked = _s.CwWideFilter;
            CmbCwFilter.SelectedIndex = Math.Max(0, Array.IndexOf(CwFilters, _s.CwFilterHz));
            SldWfIntensity.Value = _s.WfIntensity;
            Wf.Intensity = _s.WfIntensity;
            SldWfContrast.Value = Math.Clamp(_s.WfContrast, 10, 100);
            Wf.Contrast = SldWfContrast.Value;
            CmbWfPalette.SelectedIndex = Math.Clamp(_s.WfPalette, 0, WaterfallPalettes.Names.Length - 1);
            Wf.PaletteIndex = _s.WfPalette;
            PanView.PaletteIndex = _s.WfPalette;
            CmbCwEngine.SelectedIndex = _s.CwNeural ? 0 : 1;
            TxtMyCall.Text = _s.Callsign;
            TxtCwCall.Text = _s.CwCall;
            TxtCwNr.Text = _s.CwNr.ToString("D3");
            ChkAutoUnmute.IsChecked = _s.AutoUnmute;
            Wf.PitchHz = _s.CwPitch;
            FillAudioDevices();
            UpdateVolumeLabels();
            UpdatePttMethodPanels();
            RefreshFKeyNames();
            _loading = false;
        }

        private void FillAudioDevices()
        {
            var ins = _node.Audio.Inputs();
            var outs = _node.Audio.Outputs();
            CmbIn.ItemsSource = ins;
            // 0.6.6 (Claude): canale dell'ingresso stereo
            CmbInCh.ItemsSource = new[] { "Canale: entrambi (media)", "Canale: solo sinistro", "Canale: solo destro" };
            CmbInCh.SelectedIndex = Math.Clamp(_s.InputChannel, 0, 2);
            ChkInAgc.IsChecked = _s.InputAutoGain;   // 0.6.7 (Claude)
            ChkInAgc.IsVisible = _s.Role == NodeRole.Server;
            CmbOut.ItemsSource = outs;
            CmbOutCompact.ItemsSource = outs;
            CmbIn.SelectedItem = ins.Contains(_s.InputDevice) ? _s.InputDevice : null;
            CmbOut.SelectedItem = outs.Contains(_s.OutputDevice) ? _s.OutputDevice : null;
            if (CmbIn.SelectedIndex < 0 && ins.Count > 0) CmbIn.SelectedIndex = 0;
            if (CmbOut.SelectedIndex < 0 && outs.Count > 0) CmbOut.SelectedIndex = 0;
            CmbOutCompact.SelectedIndex = CmbOut.SelectedIndex;
            _s.InputDevice = CmbIn.SelectedItem as string ?? "";
            _s.OutputDevice = CmbOut.SelectedItem as string ?? "";
        }

        private void HookEvents()
        {
            CmbDevIn.SelectionChanged += (_, _) => ServerDeviceChosen();
            CmbDevOut.SelectionChanged += (_, _) => ServerDeviceChosen();
            _node.ServerDevicesChanged += () => Dispatcher.UIThread.Post(() =>
            {
                _loading = true;
                FillAudioDevices();
                _loading = false;
            });
            CmbTheme.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbTheme.SelectedIndex < 0) return;
                _s.Theme = Themes.All[CmbTheme.SelectedIndex].Key;
                _s.Save();
                Themes.Apply(_s.Theme);
                InvalidateVisual();
            };
            BtnSettings.Click += async (_, _) => await OpenSettings();
            BtnLog.Click += (_, _) =>
            {
                if (_logWindow != null) { _logWindow.Activate(); return; }
                _logWindow = new LogWindow(_node, _s);
                _logWindow.Closed += (_, _) => _logWindow = null;
                _logWindow.Show(this);
            };
            BtnSwap.Click += async (_, _) =>
            {
                if (await Dialogs.YesNo(this, "Vuoi chiedere al peer di invertire i ruoli? Il server diventerà client e viceversa."))
                    _node.RequestSwap();
            };
            BtnHelp.Click += async (_, _) => await new HelpWindow().ShowDialog(this);
            BtnGithub.Click += (_, _) => OpenUrl("https://github.com/" + Support.Repo);
            BtnKofi.Click += (_, _) => OpenUrl("https://ko-fi.com/ic8tem");

            BtnSetQrg.Click += (_, _) => SendQrg();
            // server abbinati (client): scelta, uno per volta
            CmbServer.SelectionChanged += async (_, _) => await OnServerPicked();
            BtnNewServer.Click += (_, _) => ShowPairing();
            _node.ServersChanged += () => Dispatcher.UIThread.Post(FillServers);
            FillServers();
            // rotella sulle cifre: cambia la cifra sotto il mouse (con riporto sulle altre)
            TxtQrg.PointerWheelChanged += (_, e) => OnQrgWheel(TxtQrg, false, e);
            TxtQrgB.PointerWheelChanged += (_, e) => OnQrgWheel(TxtQrgB, true, e);
            TxtQrg.Cursor = TxtQrgB.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
            ToolTip.SetTip(TxtQrg, "Rotella del mouse su una cifra: cambia quella cifra");
            ToolTip.SetTip(TxtQrgB, "Rotella del mouse su una cifra: cambia quella cifra");
            _qrgTimer.Tick += (_, _) => FlushQrg();
            TxtNewQrg.KeyDown += (_, e) => { if (e.Key == Key.Enter) SendQrg(); };

            // VFO B e split
            BtnAB.Click += (_, _) => _node.VfoOp("XCHG");
            BtnAeqB.Click += (_, _) => _node.VfoOp("CPY");
            BtnSplit.Click += (_, _) =>
            {
                bool on = BtnSplit.IsChecked == true;
                if (on && _tel.FreqHz > 0) _node.SetVfoB(_tel.FreqHz + (long)Math.Round(_offsetKhz * 1000));
                _node.SetSplit(on);
                UpdateSplitNote(on);
            };
            BtnOffMinus.Click += (_, _) => SetOffset(_offsetKhz - OffsetStep);
            BtnOffPlus.Click += (_, _) => SetOffset(_offsetKhz + OffsetStep);
            TxtOffset.KeyDown += (_, e) => { if (e.Key == Key.Enter) ParseOffsetBox(); };
            TxtOffset.LostFocus += (_, _) => ParseOffsetBox();
            TxtOffset.PointerWheelChanged += (_, e) => { SetOffset(_offsetKhz + Math.Sign(e.Delta.Y) * OffsetStep); e.Handled = true; };

            // potenza
            SldPower.ValueChanged += (_, e) =>
            {
                if (_loading) return;
                _powerPending = e.NewValue;
                _powerPendingAt = DateTime.UtcNow;
                TxtPower.Text = FormatPower(e.NewValue);
            };
            SldPower.PointerWheelChanged += (_, e) =>
            {
                double step = _tel.PowerInWatts ? 5 : 5;
                SldPower.Value = Math.Clamp(SldPower.Value + Math.Sign(e.Delta.Y) * step, SldPower.Minimum, SldPower.Maximum);
                e.Handled = true;
            };

            // audio
            SldRx.ValueChanged += (_, _) => { if (!_loading) { _loading = true; SldRxCompact.Value = SldRx.Value; _loading = false; SaveVolumes(); } };
            SldRxCompact.ValueChanged += (_, _) => { if (!_loading) { _loading = true; SldRx.Value = SldRxCompact.Value; _loading = false; SaveVolumes(); } };
            SldTx.ValueChanged += (_, _) => { if (!_loading) SaveVolumes(); };
            foreach (var tb in new[] { TxtRxBoost, TxtTxBoost, TxtRxBoostCompact })
            {
                tb.LostFocus += (_, _) => SaveBoosts(tb);
                tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveBoosts(tb); };
            }
            CmbIn.SelectionChanged += (_, _) => AudioDeviceChanged(CmbIn);
            CmbOut.SelectionChanged += (_, _) => AudioDeviceChanged(CmbOut);
            CmbInCh.SelectionChanged += (_, _) => AudioDeviceChanged(CmbInCh);   // 0.6.6 (Claude)
            ChkInAgc.IsCheckedChanged += (_, _) =>   // 0.6.7 (Claude)
            {
                _s.InputAutoGain = ChkInAgc.IsChecked == true;
                _s.Save();
                _node.Audio.AutoGain = _s.Role == NodeRole.Server && _s.InputAutoGain;
            };
            CmbOutCompact.SelectionChanged += (_, _) => AudioDeviceChanged(CmbOutCompact);

            // PTT
            BtnPtt.PointerPressed += (_, e) => { e.Pointer.Capture(BtnPtt); SetManualPtt(true); e.Handled = true; };
            BtnPtt.PointerReleased += (_, e) => { e.Pointer.Capture(null); SetManualPtt(false); e.Handled = true; };
            BtnPtt.PointerCaptureLost += (_, _) => { if (_manualPtt) SetManualPtt(false); };
            ChkSpace.IsCheckedChanged += (_, _) => { if (!_loading) { _s.PttWithSpace = ChkSpace.IsChecked == true; _s.Save(); } };
            CmbPttMethod.SelectionChanged += (_, _) => PttMethodChanged();
            CmbPttCom.SelectionChanged += (_, _) => PttMethodChanged();
            CmbCwMethod.SelectionChanged += (_, _) => PttMethodChanged();
            CmbCwCom.SelectionChanged += (_, _) => PttMethodChanged();
            TxtTciHost.LostFocus += (_, _) => PttMethodChanged();
            TxtTciPort.LostFocus += (_, _) => PttMethodChanged();
            TxtPttDelay.LostFocus += (_, _) =>
            {
                if (int.TryParse(TxtPttDelay.Text, out int d)) { _s.PttDelayMs = Math.Clamp(d, 0, 2000); _s.Save(); }
                TxtPttDelay.Text = _s.PttDelayMs.ToString(CultureInfo.InvariantCulture);
            };

            // schede audio del server
            BtnDevIn.Click += (_, _) => ToggleDeviceMute(true);
            BtnDevOut.Click += (_, _) => ToggleDeviceMute(false);
            SldDevIn.ValueChanged += (_, e) => { if (!_loading) { _devVolPendingIn = (float)(e.NewValue / 100); _devVolAt = DateTime.UtcNow; _devUserAt = DateTime.UtcNow; } };
            SldDevOut.ValueChanged += (_, e) => { if (!_loading) { _devVolPendingOut = (float)(e.NewValue / 100); _devVolAt = DateTime.UtcNow; _devUserAt = DateTime.UtcNow; } };
            ChkAutoUnmute.IsCheckedChanged += (_, _) =>
            {
                if (_loading) return;
                bool on = ChkAutoUnmute.IsChecked == true;
                _devUserAt = DateTime.UtcNow;
                if (_s.Role == NodeRole.Server) { _s.AutoUnmute = on; _s.Save(); _node.RefreshDeviceState(); }
                else _node.SetRemoteAutoUnmute(on);
            };

            // keyer
            BtnMacros.Click += async (_, _) => await OpenMacros();
            SldKeyerVol.ValueChanged += (_, _) => { if (!_loading) { _s.KeyerVolume = (int)SldKeyerVol.Value; _s.Save(); _clips.Clear(); } };
            CmbFilter.SelectionChanged += (_, _) => { if (!_loading && CmbFilter.SelectedIndex >= 0) { _s.KeyerFilter = CmbFilter.SelectedIndex; _s.Save(); _clips.Clear(); } };
            CmbComp.SelectionChanged += (_, _) => { if (!_loading && CmbComp.SelectedIndex >= 0) { _s.KeyerCompDb = CmbComp.SelectedIndex == 0 ? 0 : CmbComp.SelectedIndex + 2; _s.Save(); _clips.Clear(); } };
            CmbCwTxSpeed.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbCwTxSpeed.SelectedIndex < 0) return;
                _s.CwSpeedWpm = CmbCwTxSpeed.SelectedIndex + 5;
                _s.Save();
                _node.SetKeySpeed(_s.CwSpeedWpm);
            };
            TxtCwCall.LostFocus += (_, _) => { _s.CwCall = (TxtCwCall.Text ?? "").Trim().ToUpperInvariant(); TxtCwCall.Text = _s.CwCall; _s.Save(); };
            TxtCwNr.LostFocus += (_, _) =>
            {
                if (int.TryParse(TxtCwNr.Text, out int n)) _s.CwNr = Math.Clamp(n, 0, 99999);
                TxtCwNr.Text = _s.CwNr.ToString("D3");
                _s.Save();
            };

            // CW
            TxtPitch.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyPitchFromBox(); };
            TxtPitch.LostFocus += (_, _) => ApplyPitchFromBox();
            BtnReadPitch.Click += (_, _) => { if (_tel.CwPitch >= 200) SetPitch(_tel.CwPitch, false); };
            CmbCwWidth.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbCwWidth.SelectedIndex < 0) return;
                _s.CwDecodeWidth = CwWidths[CmbCwWidth.SelectedIndex];
                _s.Save();
                lock (_decLock) _decoder.Configure(_s.CwPitch, _s.CwDecodeWidth);
            };
            CmbCwRxSpeed.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbCwRxSpeed.SelectedIndex < 0) return;
                _s.CwRxWpm = CmbCwRxSpeed.SelectedIndex * 5;
                _s.Save();
                _decoder.FixedWpm = _s.CwRxWpm;
            };
            SldThreshold.ValueChanged += (_, _) =>
            {
                if (_loading) return;
                _s.CwThreshold = (int)SldThreshold.Value;
                _decoder.ThresholdFactor = ThresholdOf(_s.CwThreshold);
                _s.Save();
            };
            Wf.FrequencyClicked += OnWaterfallClick;
            SldWfIntensity.ValueChanged += (_, e) => { if (!_loading) { _s.WfIntensity = (int)e.NewValue; Wf.Intensity = e.NewValue; _s.Save(); } };
            SldWfContrast.ValueChanged += (_, e) => { if (!_loading) { _s.WfContrast = (int)e.NewValue; Wf.Contrast = e.NewValue; _s.Save(); } };
            CmbWfPalette.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbWfPalette.SelectedIndex < 0) return;
                _s.WfPalette = CmbWfPalette.SelectedIndex;
                Wf.PaletteIndex = _s.WfPalette;
                PanView.PaletteIndex = _s.WfPalette;
                _s.Save();
            };
            CmbCwEngine.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbCwEngine.SelectedIndex < 0) return;
                bool neural = CmbCwEngine.SelectedIndex == 0;
                lock (_decLock)
                {
                    _decoder.Neural = neural;
                    foreach (var d in _extraDecoders) d.Neural = neural;
                }
                if (neural && !_decoder.Neural)
                {
                    // modello non caricato: si resta sul classico e lo si dice
                    Program.LogError("DeepCW: " + _decoder.NeuralError);
                    TxtNotice.Text = "DeepCW non disponibile: " + _decoder.NeuralError;
                    TxtNotice.IsVisible = true;
                    neural = false;
                    _loading = true; CmbCwEngine.SelectedIndex = 1; _loading = false;
                }
                _s.CwNeural = neural;
                _s.Save();
            };
            ChkWideFilter.IsCheckedChanged += (_, _) => { if (_loading) return; _s.CwWideFilter = ChkWideFilter.IsChecked == true; _s.Save(); ApplyCwFilter(); };
            CmbCwFilter.SelectionChanged += (_, _) =>
            {
                if (_loading || CmbCwFilter.SelectedIndex < 0) return;
                _s.CwFilterHz = CwFilters[CmbCwFilter.SelectedIndex];
                _s.Save();
                ApplyCwFilter();
            };

            // collegamento
            BtnCopyFallback.Click += async (_, _) => await Dialogs.CopyText(this, TxtFallbackCode.Text ?? "");
            BtnFallbackConnect.Click += async (_, _) =>
            {
                if (_node.UseFallbackCode(TxtFallbackInput.Text ?? "")) { TxtNotice.Text = "Codice accettato, mi collego…"; TxtNotice.IsVisible = true; }
                else await Dialogs.Info(this, "Codice non valido: controlla di averlo scritto bene.");
            };
        }

        // ================================================================= ruoli

        private bool IsClient => _s.Role == NodeRole.Client;

        private void ApplyRoleTexts()
        {
            ApplyAdoptedRole();
            bool server = !IsClient;
            TxtRoleBadge.Text = server ? "SERVER" : "CLIENT";
            TxtRoleLine.Text = server
                ? $"{_s.Callsign} · server: la radio è collegata qui · audio cifrato AES-256"
                : $"{_s.Callsign} · client del server di {(_s.PeerCallsign.Length > 0 ? _s.PeerCallsign : "—")} · audio cifrato AES-256";
            TxtRadioTitle.Text = server
                ? "RADIO · IN LOCALE · " + (_s.UseExternalRigctld ? $"rigctld {_s.ExternalRigctldHost}:{_s.ExternalRigctldPort}" : "HAMLIB")
                : "RADIO REMOTA" + (_tel.RigName.Length > 0 ? " · " + _tel.RigName.ToUpperInvariant() : "");
            TxtPeerTitle.Text = server ? "CLIENT (OPERATORE REMOTO)" : "SERVER (STAZIONE RADIO)";
            PanelServerPick.IsVisible = !server;
            TxtClientIpLabel.Text = server ? "IP client" : "Mio IP (client)";
            TxtNetLocalLabel.Text = server ? "Rete server" : "Rete client";
            TxtNetPeerLabel.Text = server ? "Rete client" : "Rete server";
            TxtPeerLevelLabel.Text = server ? "Livello audio ricevuto dal client" : "Livello audio ricevuto dal server";
            TxtInLabel.Text = server ? "Ingresso: audio RX della radio (va al client)" : "Microfono (verso la radio)";
            TxtOutLabel.Text = server ? "Uscita: verso l'ingresso TX della radio" : "Altoparlante (dalla radio)";
            TxtRxTitle.Text = server ? "Audio dal client · verso la radio" : "RX · audio ricevuto";
            TxtTxTitle.Text = server ? "Audio della radio · verso il client" : "TX · audio inviato";
            ExpPtt.IsVisible = server;
            PanelPttInfo.IsVisible = !server;
            TabKeyer.IsVisible = !server;
            if (server)
            {
                TabCw.IsVisible = false;
                if (Tabs.SelectedItem == TabKeyer || Tabs.SelectedItem == TabCw || Tabs.SelectedItem == null) Tabs.SelectedItem = TabAudio;
            }
            else if (Tabs.SelectedItem == null) Tabs.SelectedItem = TabKeyer;
            ApplyOptionalParts();
            PanelFallbackServer.IsVisible = false;
            PanelFallbackClient.IsVisible = false;
            TxtRadioModel.Text = "Radio: " + (server ? (string.IsNullOrEmpty(_s.RigModelName) ? "non configurata" : $"{_s.RigModelName} su {_s.RigCom}") : (_tel.RigName.Length > 0 ? _tel.RigName : "del server"));
            TxtMyCall.Text = _s.Callsign;
            ApplyDirectTexts();
            UpdateModeLayout();
        }

        /// <summary>0.5.0: client diretto alla radio Icom in rete: niente server, abbinamenti, router né scambio dei ruoli.</summary>
        private void ApplyDirectTexts()
        {
            bool direct = _node.IsDirect;
            BtnSwap.IsVisible = !direct;
            ChipUpnp.IsVisible = !direct;
            BtnNewServer.IsVisible = !direct;
            if (!direct) return;
            var prof = _node.DirectProfile ?? IcomRadioProfiles.ByKey(_s.IcomLanModel);
            string radio = prof?.Key ?? (_tel.RigName.Length > 0 ? _tel.RigName : "Icom");
            TxtRoleBadge.Text = "DIRETTO";
            TxtRoleLine.Text = $"{_s.Callsign} · client diretto alla radio {radio} in rete ({_s.IcomLanHost}) · senza server";
            TxtRadioTitle.Text = "RADIO IN RETE · " + radio.ToUpperInvariant() + " · COLLEGAMENTO DIRETTO";
            TxtPeerTitle.Text = prof?.Kns == true ? "RADIO (KENWOOD KNS, TCP 60000 · UDP 60001)" : "RADIO (LAN ICOM, UDP 50001)";
            PanelServerPick.IsVisible = false;
            TxtPeerLevelLabel.Text = "Livello audio ricevuto dalla radio";
            TxtRadioModel.Text = "Radio: " + radio + (prof != null ? (prof.Kns ? " · KNS" : $" · CI-V {prof.CivAddr:X2}h") + $" · Hamlib {prof.HamlibModel}" : "") + " · " + _node.DirectRadioStatus;
        }

        private async void OnRoleChanged()
        {
            _node.Audio.Keyer.Stop();
            ApplyRoleTexts();
            _loading = true;
            FillAudioDevices();
            _loading = false;
            _node.RestartAudio();
            _tel = new RigTelemetry();
            RefreshRadio();
            if (IsClient) _hotkeys.Start(); else _hotkeys.Dispose();
            await Dialogs.Info(this, IsClient ? "Ruoli invertiti: questo PC ora è il CLIENT." : "Ruoli invertiti: questo PC ora è il SERVER.");
        }

        private async void AskSwap(Action<bool> answer)
        {
            bool ok = await Dialogs.YesNo(this, $"{(_s.PeerCallsign.Length > 0 ? _s.PeerCallsign : "Il peer")} chiede di invertire i ruoli. Accetti?");
            answer(ok);
        }

        private async System.Threading.Tasks.Task OpenSettings()
        {
            var w = new SettingsWindow(_s, _node);
            await w.ShowDialog(this);
            if (w.Saved || w.PairingReset)
            {
                ApplyRoleTexts();
                _node.ApplyAudioSettings();      // prima degli elenchi: con il CAT via TCI compare la scheda «TCI»
                _loading = true;
                FillAudioDevices();
                TxtTciHost.Text = _s.TciHost;
                TxtTciPort.Text = _s.TciPort.ToString(CultureInfo.InvariantCulture);
                _loading = false;
                if (w.RigChanged && _s.Role == NodeRole.Server) _node.Rig.Start();
                if (w.AudioChanged && _s.Role == NodeRole.Server) _node.RestartAudio();
                if (w.DigitalChanged) _node.StartDigital();
                if (w.DirectChanged && _node.IsDirect) _node.RestartDirect();
                if (w.TciChanged && _s.Role == NodeRole.Client) _node.StartTciServer();
                if (w.SerialInputChanged) StartSerialInput();
                StartPaddle();
                StartWinKeyer();
                _node.ApplyAudioSettings();
                ChkSquelch.IsChecked = _s.VoiceSquelch;
                if ((w.PanChanged || w.RigChanged) && _s.Role == NodeRole.Server) _node.RestartPanadapter();
                if (w.WebChanged && _s.Role == NodeRole.Server) _node.RestartWeb();
                if (w.RotorsChanged && _s.Role == NodeRole.Server) _node.RestartRotors();   // 0.6.5
                ApplyOptionalParts();
                FillMemories();
                if (w.PairingReset) ShowPairing();
            }
        }

        // ================================================================= modo CW / fonia

        /// <summary>In CW apre il filtro della radio alla larghezza scelta, così la cascata 0-2000 Hz mostra i segnali.</summary>
        private void ApplyCwFilter()
        {
            if (!IsClient || !RigTelemetry.IsCw(_tel.Mode) || !_s.CwWideFilter) return;
            _node.SetPassband(_tel.Mode, _s.CwFilterHz);
        }

        private void UpdateModeLayout()
        {
            bool cw = IsClient && RigTelemetry.IsCw(_tel.Mode);
            _cwActive = cw;
            if (cw && !_cwLayout) ApplyCwFilter();     // appena si entra in CW
            if (cw == _cwLayout && TabCw.IsVisible == cw) { RefreshFKeyNames(); return; }
            _cwLayout = cw;
            TabCw.IsVisible = cw;
            if (cw) Tabs.SelectedItem = TabCw;                              // entrando in CW si vede la cascata
            else if (Tabs.SelectedItem == TabCw) Tabs.SelectedItem = IsClient ? TabKeyer : TabAudio;
            RowWav.IsVisible = !cw;
            RowCw.IsVisible = cw;
            TxtKeyerTitle.Text = cw ? "CW KEYER · 8 macro di testo" : "VOICE KEYER · 8 messaggi WAV";
            TxtKeyerDest.Text = cw ? "In SSB gli stessi tasti tornano messaggi WAV" : "Destinazione: radio remota, tramite il server (come in locale)";
            BtnMacros.Content = cw ? "Macro…" : "File WAV…";
            BtnMacros.Classes.Set("accent", cw);
            if (cw) { _node.Audio.Keyer.Stop(); }
            RefreshFKeyNames();
            RefreshKeyerStatus();
            UpdateSplitNote(BtnSplit.IsChecked == true);
            SetOffsetDisplay(_offsetKhz);
        }

        private void RefreshFKeyNames()
        {
            bool cw = _cwLayout;
            for (int i = 0; i < 8; i++)
            {
                string name = cw
                    ? _s.CwMacros[i].Name
                    : (string.IsNullOrEmpty(_s.WavMemories[i]) ? "—" : Path.GetFileNameWithoutExtension(_s.WavMemories[i]));
                _fNames[i].Text = string.IsNullOrWhiteSpace(name) ? "—" : name;
            }
        }

        // ================================================================= tasti F e keyer

        private void FKey(int i)
        {
            if (!IsClient || i < 0 || i > 7) return;
            if (!_node.Connected) { TxtKeyerStatus.Text = "Non collegato al server"; return; }
            if (TxRefusedHere()) { TxtKeyerStatus.Text = "Trasmissione non permessa: " + _tel.TxDenied; return; }
            if (_cwLayout)
            {
                string text = _s.ExpandMacro(_s.CwMacros[i].Text);
                if (text.Trim().Length == 0) { TxtKeyerStatus.Text = $"F{i + 1}: macro vuota (usa il pulsante Macro…)"; return; }
                _node.SendMorse(text);
                TxtKeyerStatus.Text = $"TX CW  F{i + 1}  «{text}»  · Esc interrompe";
                return;
            }
            var clip = GetClip(i, out string? err);
            if (clip == null) { TxtKeyerStatus.Text = err ?? $"F{i + 1}: nessun file assegnato (usa il pulsante File WAV…)"; return; }
            _node.Audio.Keyer.Enqueue(i, clip);
        }

        private short[]? GetClip(int i, out string? error)
        {
            error = null;
            string rel = _s.WavMemories[i];
            if (string.IsNullOrEmpty(rel)) return null;
            string path = Path.IsPathRooted(rel) ? rel : Path.Combine(AppSettings.WavFolder, rel);
            string key = $"{path}|{_s.KeyerVolume}|{_s.KeyerFilter}|{_s.KeyerCompDb}";
            if (_clips.TryGetValue(i, out var c) && c.key == key) return c.clip;
            try
            {
                var clip = Dsp.PrepareClip(path, _s.KeyerVolume, _s.KeyerFilter, _s.KeyerCompDb);
                _clips[i] = (key, clip);
                return clip;
            }
            catch (Exception ex)
            {
                error = $"F{i + 1}: {ex.Message}";
                return null;
            }
        }

        private void StopKeyer()
        {
            _node.Audio.Keyer.Stop();
            if (_cwLayout) _node.StopMorse();
            TxtKeyerStatus.Text = "Interrotto";
        }

        private void RefreshKeyerStatus()
        {
            var k = _node.Audio.Keyer;
            for (int i = 0; i < 8; i++) _fButtons[i].Classes.Set("accent", k.Active && k.CurrentIndex == i);
            if (_cwLayout)
            {
                if (!TxtKeyerStatus.Text!.StartsWith("TX CW"))
                    TxtKeyerStatus.Text = "Pronto · F1..F8 mandano il testo della macro al server, che lo trasmette in CW (" + (_tel.PttInfo.Contains("CW via CAT") ? "keyer della radio via CAT" : "tasto su porta seriale") + ") · Ctrl+Alt+F1..F8 da altri programmi · Esc interrompe";
                return;
            }
            if (k.Active && k.CurrentIndex >= 0)
                TxtKeyerStatus.Text = $"TX  F{k.CurrentIndex + 1}  {_fNames[k.CurrentIndex].Text}  · in coda: {k.Queued} · Esc interrompe";
            else if (k.Active)
                TxtKeyerStatus.Text = $"PTT attivo, attendo {k.DelayMs} ms…";
            else
                TxtKeyerStatus.Text = "Pronto · F1..F8 (Ctrl+Alt+F1..F8 da altri programmi), Esc interrompe · il microfono è escluso mentre parte un messaggio";
        }

        private async System.Threading.Tasks.Task OpenMacros()
        {
            if (_cwLayout)
            {
                var w = new MacroCwWindow(_s, _node);
                await w.ShowDialog(this);
            }
            else
            {
                var w = new WavMemoriesWindow(_s, _node);
                await w.ShowDialog(this);
                _clips.Clear();
            }
            RefreshFKeyNames();
        }

        // ================================================================= tastiera

        private bool FocusInTextBox() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

        private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
        {
            if (FocusInTextBox() && e.Key != Key.Escape) return;
            if (_paddle != null && _s.UsbKeyEnabled && (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl))
            {
                _paddle.Paddle(e.Key == Key.LeftCtrl, true);   // VBand / Vail: Ctrl sinistro = punto, destro = linea
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Space && _s.PttWithSpace)
            {
                if (!_manualPtt) SetManualPtt(true);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape) { StopKeyer(); e.Handled = true; return; }
            if (e.Key >= Key.F1 && e.Key <= Key.F8 && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0)
            {
                FKey(e.Key - Key.F1);
                e.Handled = true;
            }
        }

        private void OnKeyUpTunnel(object? sender, KeyEventArgs e)
        {
            if (_paddle != null && _s.UsbKeyEnabled && (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl))
            {
                _paddle.Paddle(e.Key == Key.LeftCtrl, false);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Space && _s.PttWithSpace && !FocusInTextBox())
            {
                if (_manualPtt) SetManualPtt(false);
                e.Handled = true;
            }
        }

        // ================================================================= PTT

        /// <summary>Client: pedale PTT e tasto CW meccanico (o porta virtuale di un altro programma) sulla seriale.</summary>
        /// <summary>Tasto CW USB (VBand, Vail in modo tastiera) e MIDI (Vail, TinyMIDI): manipolatore locale, eventi al server.</summary>
        private void StartPaddle()
        {
            _midi?.Dispose(); _midi = null;
            _paddle?.Dispose(); _paddle = null;
            _node.Audio.SidetoneOn = false;
            if (!_s.UsbKeyEnabled && !_s.MidiKeyEnabled) return;
            var k = new IpTrxCtrl.Audio.PaddleKeyer { Wpm = _s.UsbKeyWpm, Iambic = _s.UsbKeyIambic, ModeB = _s.UsbKeyModeB, Swap = _s.UsbKeySwap };
            k.Key += (down, ms) =>
            {
                _node.SendCwKey(down, ms);
                if (_s.KeySidetone) { _node.Audio.SidetonePitch = _s.CwPitch; _node.Audio.SidetoneOn = down; }
            };
            _paddle = k;
            SessionLog.Write($"TASTO USB {(_s.UsbKeyEnabled ? "tastiera (Ctrl sinistro e destro)" : "")}{(_s.MidiKeyEnabled ? " MIDI " + _s.MidiKeyDevice : "")} · {(_s.UsbKeyIambic ? "iambico " + (_s.UsbKeyModeB ? "B" : "A") : "verticale")} {_s.UsbKeyWpm} WPM");
            if (_s.MidiKeyEnabled)
            {
                try
                {
                    var m = new IpTrxCtrl.Platform.MidiInput(_s.MidiKeyDevice);
                    m.Contact += (what, down) =>
                    {
                        if (what == 0) k.SetStraight(down);
                        else k.Paddle(what == 1, down);
                    };
                    _midi = m;
                }
                catch (Exception ex)
                {
                    SessionLog.Write("TASTO MIDI non apribile: " + ex.Message);
                    TxtNotice.Text = "Tasto MIDI non disponibile: " + ex.Message;
                    TxtNotice.IsVisible = true;
                }
            }
        }

        private void StartSerialInput()
        {
            _serialIn?.Dispose();
            _serialIn = null;
            if (_s.Role != NodeRole.Client || string.IsNullOrEmpty(_s.InputCom)) return;
            try
            {
                var si = new IpTrxCtrl.Platform.SerialInput(_s.InputCom, _s.InputPttPin, _s.InputCwPin);
                si.PttChanged += on => Dispatcher.UIThread.Post(() => SetManualPtt(on));
                si.CwKeyChanged += (down, ms) => _node.SendCwKey(down, ms);
                _serialIn = si;
                SessionLog.Write($"INGRESSO seriale {_s.InputCom}: PTT su {_s.InputPttPin}, tasto CW su {_s.InputCwPin}");
            }
            catch (Exception ex)
            {
                SessionLog.Write($"INGRESSO seriale {_s.InputCom} non apribile: {ex.Message}");
                TxtNotice.Text = $"Porta seriale {_s.InputCom} (pedale / tasto) non apribile: {ex.Message}";
                TxtNotice.IsVisible = true;
            }
        }

        private void SetManualPtt(bool on)
        {
            if (on && TxRefusedHere()) return;
            _manualPtt = on;
            if (!on && _node.Audio.Keyer.Active) return;   // il keyer gestisce il suo PTT
            _node.SetPttLocal(on);
            ShowPttState(on);
        }

        private void ShowPttState(bool on)
        {
            if (on)
            {
                BtnPtt.Background = this.FindResource("B.Tx") as IBrush;
                BtnPtt.BorderBrush = this.FindResource("B.Tx") as IBrush;
                TxtPtt.Foreground = Brushes.White;
                TxtPtt.Text = _node.Audio.Keyer.Active ? "TX · MESSAGGIO" : "IN TRASMISSIONE";
            }
            else
            {
                BtnPtt.Background = this.FindResource("B.Inset") as IBrush;
                BtnPtt.BorderBrush = this.FindResource("B.Border") as IBrush;
                TxtPtt.Foreground = this.FindResource("B.Text") as IBrush;
                TxtPtt.Text = "PTT (PREMI E TIENI)";
            }
        }

        private void PttMethodChanged()
        {
            if (_loading) return;
            _s.PttMethod = (PttMethod)Math.Max(0, CmbPttMethod.SelectedIndex);
            string com = CmbPttCom.SelectedItem as string ?? "";
            _s.PttCom = com.StartsWith("(") ? "" : com;
            _s.TciHost = string.IsNullOrWhiteSpace(TxtTciHost.Text) ? "127.0.0.1" : TxtTciHost.Text.Trim();
            if (int.TryParse(TxtTciPort.Text, out int p) && p > 0 && p < 65536) _s.TciPort = p;
            _s.CwMethod = (CwMethod)Math.Max(0, CmbCwMethod.SelectedIndex);
            string cwCom = CmbCwCom.SelectedItem as string ?? "";
            _s.CwCom = cwCom.StartsWith("(") ? "" : cwCom;
            _s.Save();
            UpdatePttMethodPanels();
            if (_s.Role == NodeRole.Server) _node.Rig.Start();
        }

        private void UpdatePttMethodPanels()
        {
            PanelPttCom.IsVisible = _s.PttMethod == PttMethod.Rts || _s.PttMethod == PttMethod.Dtr;
            PanelTci.IsVisible = _s.PttMethod == PttMethod.Tci;
            PanelCwCom.IsVisible = _s.CwMethod != CwMethod.Cat;
            var plan = KeyingPlan.Resolve(_s);
            TxtKeyingNote.Text = plan.Note;
            TxtKeyingNote.IsVisible = plan.Note.Length > 0;
        }

        // ================================================================= frequenza, split, potenza

        private void SendQrg()
        {
            string txt = (TxtNewQrg.Text ?? "").Trim().Replace(".", "").Replace(",", "").Replace(" ", "");
            long hz = 0;
            if (txt.Length > 0 && !long.TryParse(txt, out hz))
            {
                _ = Dialogs.Info(this, "Scrivi la frequenza in Hz, per esempio 14025000.");
                return;
            }
            _node.SetFreqMode(hz, CmbMode.SelectedItem as string ?? "");
        }

        private double OffsetStep => _cwLayout || RigTelemetry.IsCw(_tel.Mode) ? 0.1 : 1.0;

        private void SetOffset(double khz)
        {
            double step = OffsetStep;
            khz = Math.Clamp(Math.Round(khz / step) * step, -50, 50);
            _offsetKhz = khz;
            _offsetEditedAt = DateTime.UtcNow;
            SetOffsetDisplay(khz);
            if (_tel.FreqHz > 0) _node.SetVfoB(_tel.FreqHz + (long)Math.Round(khz * 1000));
        }

        private void SetOffsetDisplay(double khz)
        {
            bool old = _loading;
            _loading = true;
            if (!TxtOffset.IsFocused)
                TxtOffset.Text = (khz >= 0 ? "+" : "−") + Math.Abs(khz).ToString(OffsetStep < 1 ? "0.0" : "0", CultureInfo.InvariantCulture).Replace('.', ',') + " kHz";
            _loading = old;
        }

        private void ParseOffsetBox()
        {
            string t = (TxtOffset.Text ?? "").Replace("kHz", "").Replace("−", "-").Replace(",", ".").Replace("+", "").Trim();
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) SetOffset(v);
            else SetOffsetDisplay(_offsetKhz);
        }

        private void UpdateSplitNote(bool split)
        {
            string step = OffsetStep < 1 ? "0,1 kHz in CW" : "1 kHz in fonia";
            string note = (split ? "SPLIT attivo · RX su VFO A, TX su VFO B" : "TX e RX su VFO A")
                          + $" · offset: passo {step}, da −50 a +50 kHz, rotella del mouse = un passo";
            ToolTip.SetTip(BtnSplit, note);
            ToolTip.SetTip(TxtOffset, note);
            TxtVfoALabel.Text = split ? "VFO A · RX" : "VFO A";
            TxtVfoBLabel.Text = split ? "VFO B · TX" : "VFO B";
        }

        private string FormatPower(double v) =>
            _tel.PowerInWatts ? $"{v:F0} W" : $"{v:F0} %";

        // ================================================================= aggiornamento indicatori

        private void OnUiTick()
        {
            if (_node.LocalPtt || _tel.Transmitting || _manualPtt) _lastTxSeen = DateTime.UtcNow;
            TickExtras();
            TickAdopted();
            var st = _node.Stats;
            PbRx.Value = st.RxPeak * 100;
            PbRxCompact.Value = st.RxPeak * 100;
            PbPeerLevel.Value = _s.Role == NodeRole.Client ? st.RxPeak * 100 : st.RxPeak * 100;
            PbTx.Value = (IsClient && !_node.LocalPtt) ? 0 : st.TxPeak * 100;

            // LED di trasmissione lampeggiante
            bool tx = IsClient ? (_tel.Transmitting || st.PeerTx) : (_tel.Transmitting || _node.LocalPtt || st.PeerTx);
            _blinkTick++;
            bool on = tx && (_blinkTick / 4) % 2 == 0;
            LedTx.Fill = this.FindResource(tx ? (on ? "B.Tx" : "B.TxDim") : "B.Track") as IBrush;

            // LED UPnP: verde lampeggiante finché il router risponde, rosso fisso se manca, grigio in ricerca
            var up = _node.Upnp.State;
            if (up == UpnpState.Ok) { LedUpnp.Fill = Brushes.LimeGreen; LedUpnp.Opacity = (_blinkTick / 5) % 2 == 0 ? 1.0 : 0.25; }
            else if (up == UpnpState.Missing) { LedUpnp.Fill = this.FindResource("B.Tx") as IBrush; LedUpnp.Opacity = 1.0; }
            else { LedUpnp.Fill = this.FindResource("B.Track") as IBrush; LedUpnp.Opacity = (_blinkTick / 3) % 2 == 0 ? 1.0 : 0.4; }
            // barra del ROS lampeggiante sopra la soglia di avviso (protezione ROS del server)
            if (_swrAlarm)
            {
                PbSwr.Foreground = this.FindResource((_blinkTick / 3) % 2 == 0 ? "B.Tx" : "B.TxDim") as IBrush;
                if (!_swrAlarmShown) { TxtSwr.Foreground = this.FindResource("B.Tx") as IBrush; _swrAlarmShown = true; }
            }
            else if (_swrAlarmShown)
            {
                PbSwr.ClearValue(ProgressBar.ForegroundProperty);
                TxtSwr.ClearValue(TextBlock.ForegroundProperty);
                _swrAlarmShown = false;
            }
            TxtLed.Text = tx ? "TX" : "RX";
            TxtLed.Foreground = this.FindResource(tx ? "B.Tx" : "B.Muted") as IBrush;

            // potenza: invio al rilascio (350 ms di quiete)
            if (_powerPending is double pv && DateTime.UtcNow - _powerPendingAt > TimeSpan.FromMilliseconds(350))
            {
                _powerPending = null;
                _powerSentAt = DateTime.UtcNow;
                _node.SetPower((float)(_tel.PowerInWatts ? pv : pv / 100.0), _tel.PowerInWatts);
            }
            // volume schede audio del server
            if ((_devVolPendingIn != null || _devVolPendingOut != null) && DateTime.UtcNow - _devVolAt > TimeSpan.FromMilliseconds(350))
            {
                if (_devVolPendingIn is float vi) SetDeviceVolume(true, vi);
                if (_devVolPendingOut is float vo) SetDeviceVolume(false, vo);
                _devVolPendingIn = null; _devVolPendingOut = null;
            }

            if (_cwActive)
            {
                string txt;
                lock (_decLock) txt = _decoded.ToString();
                if (txt.Length > 90) txt = txt[^90..];
                TxtDecoded.Text = $"{_s.CwPitch} » " + txt + "▌";
                foreach (var w in _decodeWindows) w.Tick();
            }
        }

        private void RefreshStats()
        {
            var st = _node.Stats;
            TxtConnChip.Text = st.Connected ? "Collegato" : st.Status;
            DotConn.Fill = this.FindResource(st.Connected ? "B.Bar" : "B.Track") as IBrush;
            TxtState.Text = st.Status;
            TxtLatency.Text = double.IsNaN(st.LatencyMs) ? "—" : $"{st.LatencyMs:F0} ms";
            TxtJitter.Text = st.Connected ? $"{st.JitterMs:F1} ms" : "—";
            TxtLoss.Text = st.Connected ? $"{st.LossPercent:F1} %" : "—";
            TxtBuffer.Text = $"{st.BufferMs} ms";
            TxtMqtt.Text = st.MqttOk < 0 ? "—" : st.MqttOk == 0 ? "nessun broker" : $"{st.MqttOk} broker ok";
            TxtPeerCall.Text = string.IsNullOrEmpty(_s.PeerCallsign) ? "—" : _s.PeerCallsign;
            if (!IsClient && st.Listeners.Length > 0) TxtPeerCall.Text += " · in ascolto: " + st.Listeners;
            if (IsClient && _node.ListenOnly && st.Connected) TxtPeerCall.Text += " · tu sei in solo ascolto";
            TxtPeerSince.Text = st.Connected ? $"{st.ConnectedSince:HH:mm:ss} ({DateTime.Now - st.ConnectedSince:hh\\:mm\\:ss})" : "—";
            TxtPeerLatency.Text = TxtLatency.Text;
            TxtServerIp.Text = string.IsNullOrEmpty(st.ServerEndpoint) ? "—" : st.ServerEndpoint;
            TxtClientIp.Text = string.IsNullOrEmpty(st.ClientEndpoint) ? (IsClient ? "— · LAN " + Node.LanIp() : "—") : st.ClientEndpoint;
            TxtNetLocal.Text = st.LocalNet.Length > 0 ? st.LocalNet : "verifico IPv4 / IPv6…";
            TxtNetPeer.Text = st.Connected && st.PeerNet.Length > 0 ? st.PeerNet : "—";
            if (st.Connected && st.AudioPath.Length > 0) TxtNetPeer.Text += " · audio " + st.AudioPath;
            if (st.Connected && st.PeerVersion.Length > 0) TxtNetPeer.Text += " · versione " + st.PeerVersion;
            if (st.Connected && IsClient) PanelFallbackClient.IsVisible = false;
            if (IsClient && _s.PeerCallsign.Length > 0 && !TxtRoleLine.Text!.Contains(_s.PeerCallsign)) ApplyRoleTexts();
            RefreshPanel();
        }

        /// <summary>
        /// Rotella sulla QRG: la cifra sotto il mouse sale o scende di uno (10 Hz, 100 Hz, 1 kHz…), con riporto.
        /// La frequenza si manda al massimo ogni 120 ms, e comunque l'ultimo valore arriva sempre alla radio.
        /// </summary>
        private void OnQrgWheel(TextBlock tb, bool vfoB, PointerWheelEventArgs e)
        {
            e.Handled = true;   // la finestra non scorre mentre si sintonizza
            int place = DigitPlaceAt(tb, e.GetPosition(tb));
            if (place < 0) return;
            bool session = DateTime.UtcNow - (vfoB ? _qrgWheelAtB : _qrgWheelAtA) < QrgHold;
            long cur = vfoB ? (session && _qrgPendingB > 0 ? _qrgPendingB : _tel.FreqBHz)
                            : (session && _qrgPendingA > 0 ? _qrgPendingA : _tel.FreqHz);
            if (cur <= 0) return;
            _qrgWheelAcc += e.Delta.Y;              // i touchpad danno passi frazionari
            int steps = (int)_qrgWheelAcc;
            if (steps == 0) return;
            _qrgWheelAcc -= steps;
            long step = 1;
            for (int i = 0; i < place; i++) step *= 10;
            long nf = Math.Clamp(cur + steps * step, 1_000L, 99_999_999_999L);
            if (vfoB)
            {
                if (!session) _qrgSentB = 0;
                _qrgPendingB = nf; _qrgWheelAtB = DateTime.UtcNow; TxtQrgB.Text = FormatQrg(nf);
                _offsetEditedAt = DateTime.UtcNow;
            }
            else
            {
                if (!session) _qrgSentA = 0;
                _qrgPendingA = nf; _qrgWheelAtA = DateTime.UtcNow; TxtQrg.Text = FormatQrg(nf);
            }
            if (!_qrgTimer.IsEnabled) { FlushQrg(); _qrgTimer.Start(); }
        }

        private void FlushQrg()
        {
            bool sent = false;
            if (_qrgPendingA > 0 && _qrgPendingA != _qrgSentA) { _node.SetFreqMode(_qrgPendingA, ""); _qrgSentA = _qrgPendingA; sent = true; }
            if (_qrgPendingB > 0 && _qrgPendingB != _qrgSentB) { _node.SetVfoB(_qrgPendingB); _qrgSentB = _qrgPendingB; sent = true; }
            if (!sent) _qrgTimer.Stop();
        }

        /// <summary>Posizione della cifra sotto il mouse (0 = unità di Hz), quella più vicina se il mouse è su un punto; -1 fuori dal numero.</summary>
        private static int DigitPlaceAt(TextBlock tb, Point p)
        {
            string text = tb.Text ?? "";
            if (text.Length == 0 || !char.IsDigit(text[^1])) return -1;
            var layout = tb.TextLayout;
            int best = -1;
            double bestDist = double.MaxValue, left = double.MaxValue, right = double.MinValue;
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsDigit(text[i])) continue;
                foreach (var r in layout.HitTestTextRange(i, 1))
                {
                    left = Math.Min(left, r.Left); right = Math.Max(right, r.Right);
                    double d = Math.Abs(p.X - (r.Left + r.Right) / 2);
                    if (d < bestDist) { bestDist = d; best = i; }
                }
            }
            if (best < 0 || p.X < left - 4 || p.X > right + 4) return -1;
            int place = 0;
            for (int i = best + 1; i < text.Length; i++) if (char.IsDigit(text[i])) place++;
            return place;
        }

        private static string FormatQrg(long hz) => $"{hz / 1_000_000}.{(hz / 1000) % 1000:D3}.{hz % 1000:D3}";

        private void RefreshRadio()
        {
            var t = _tel;
            bool server = !IsClient;
            _loading = true;
            try
            {
                TxtCatStatus.Text = t.CatOk ? (t.RigName.StartsWith("TCI", StringComparison.Ordinal) ? "CAT ok · TCI" : "CAT ok · rigctld") : (server ? _node.Rig.Status : (_node.Stats.Connected ? (t.Status.Length > 0 ? t.Status : "CAT del server non disponibile") : "—"));
                TxtCatStatus.Foreground = this.FindResource(t.CatOk ? "B.Ok" : "B.Muted") as IBrush;
                // mentre si gira la rotella resta il valore scelto, non quello (ancora vecchio) letto dalla radio
                if (DateTime.UtcNow - _qrgWheelAtA > QrgHold) TxtQrg.Text = t.FreqHz > 0 ? FormatQrg(t.FreqHz) : "--.---.---";
                // cascata CW: QRG reale a sinistra (CW sopra la portante, CW-R sotto)
                Wf.DialHz = t.FreqHz;
                Wf.Reverse = string.Equals(t.Mode, "CWR", StringComparison.OrdinalIgnoreCase);
                TxtMode.Text = "MHz · " + (string.IsNullOrEmpty(t.Mode) ? "—" : t.Mode);
                if (DateTime.UtcNow - _qrgWheelAtB > QrgHold) TxtQrgB.Text = t.FreqBHz > 0 ? FormatQrg(t.FreqBHz) : "--.---.---";
                TxtModeB.Text = "MHz" + (string.IsNullOrEmpty(t.Mode) ? "" : " · " + t.Mode);
                BtnSplit.IsChecked = t.Split;
                UpdateSplitNote(t.Split);
                if (t.FreqBHz > 0 && t.FreqHz > 0 && DateTime.UtcNow - _offsetEditedAt > TimeSpan.FromSeconds(3))
                {
                    _offsetKhz = Math.Clamp((t.FreqBHz - t.FreqHz) / 1000.0, -50, 50);
                    SetOffsetDisplay(_offsetKhz);
                }

                PbS.Value = RigTelemetry.SMeterPercent(t.StrengthDb);
                TxtS.Text = RigTelemetry.SMeterText(t.StrengthDb);
                if (!float.IsNaN(t.PowerW)) { PbRf.Value = Math.Clamp(t.PowerW, 0, 100); TxtRf.Text = $"{t.PowerW:F0} W"; }
                else if (!float.IsNaN(t.PowerRel)) { PbRf.Value = t.PowerRel * 100; TxtRf.Text = $"{t.PowerRel * 100:F0} %"; }
                else { PbRf.Value = 0; TxtRf.Text = "—"; }
                if (!float.IsNaN(t.Swr)) { PbSwr.Value = Math.Clamp((t.Swr - 1) / 2 * 100, 0, 100); TxtSwr.Text = $"{t.Swr:F1}"; }
                else { PbSwr.Value = 0; TxtSwr.Text = "—"; }
                UpdateSwrProtection(t);
                if (!float.IsNaN(t.TxGain)) { PbGain.Value = t.TxGain * 100; TxtGain.Text = $"{t.TxGain * 100:F0} %"; }
                else { PbGain.Value = 0; TxtGain.Text = "—"; }
                TxtMute.Text = "Mute / inibizione: " + (t.Mute < 0 ? "—" : t.Mute == 1 ? "sì" : "no");

                // potenza: 1-100 W se la radio converte in watt, altrimenti 1-100 %
                bool watts = t.PowerInWatts;
                double max = watts ? Math.Max(1, Math.Min(100, Math.Round(t.PowerMaxW))) : 100;
                SldPower.Minimum = 1;
                SldPower.Maximum = max;
                TxtPowMin.Text = watts ? "1 W" : "1 %";
                TxtPowMax.Text = watts ? $"{max:F0} W" : "100 %";
                string rig = t.RigName.Length > 0 ? t.RigName : (server ? _s.RigModelName : "radio");
                TxtPowerUnit.Text = float.IsNaN(t.PowerSetRel) ? "—" : $"{rig} · {(watts ? "watt" : "percentuale")}";
                if (_powerPending == null && DateTime.UtcNow - _powerSentAt > TimeSpan.FromSeconds(2))
                {
                    double v = watts ? t.PowerSetW : t.PowerSetRel * 100;
                    if (!double.IsNaN(v)) { SldPower.Value = Math.Clamp(Math.Round(v), 1, max); TxtPower.Text = FormatPower(SldPower.Value); }
                    else TxtPower.Text = "—";
                }

                // pitch CW letto dalla radio
                TxtPassband.Text = t.PassbandHz > 0 ? $"Filtro radio: {t.PassbandHz} Hz" : "Filtro radio: —";
                TxtRadioPitch.Text = t.CwPitch > 0 ? $"Radio: {t.CwPitch} Hz (CAT CWPITCH)" : "Radio: — (pitch non letto)";
                if (t.CwPitch >= 200 && t.CwPitch <= 1000 && !_pitchFromRadioDone)
                {
                    _pitchFromRadioDone = true;
                    SetPitch(t.CwPitch, false);
                }
                if (t.KeySpeed >= 5 && t.KeySpeed <= 60) CmbCwTxSpeed.SelectedIndex = t.KeySpeed - 5;

                if (!server)
                {
                    TxtPttInfo.Text = t.PttInfo.Length > 0 ? t.PttInfo : "—";
                    TxtPttDelayInfo.Text = $"ritardo {t.PttDelayMs} ms";
                    if (_node.IsDirect) ApplyDirectTexts();
                    else
                    {
                        TxtRadioModel.Text = "Radio: " + (t.RigName.Length > 0 ? t.RigName : "del server");
                        TxtRadioTitle.Text = "RADIO REMOTA" + (t.RigName.Length > 0 ? " · " + t.RigName.ToUpperInvariant() : "");
                    }
                }
            }
            finally { _loading = false; }
            UpdateModeLayout();
            _loading = true;
            try { RefreshExtras(t); } finally { _loading = false; }
        }

        // ================================================================= schede audio del server

        private void RefreshDevices(DeviceStateInfo d)
        {
            if (DateTime.UtcNow - _devUserAt < TimeSpan.FromSeconds(2)) return;
            _loading = true;
            try
            {
                FillDeviceCombo(CmbDevIn, d.Inputs, d.InName);
                FillDeviceCombo(CmbDevOut, d.Outputs, d.OutName);
                TxtDevInState.Text = MuteText(d.InMute, d.InVol);
                TxtDevOutState.Text = MuteText(d.OutMute, d.OutVol);
                ChipDevIn.Background = this.FindResource(d.InMute == 1 ? "B.TxDim" : "B.Inset") as IBrush;
                ChipDevOut.Background = this.FindResource(d.OutMute == 1 ? "B.TxDim" : "B.Inset") as IBrush;
                BtnDevIn.Content = d.InMute == 1 ? "Togli mute" : "Metti mute";
                BtnDevOut.Content = d.OutMute == 1 ? "Togli mute" : "Metti mute";
                BtnDevIn.IsEnabled = d.InMute >= 0;
                BtnDevOut.IsEnabled = d.OutMute >= 0;
                if (!float.IsNaN(d.InVol)) SldDevIn.Value = d.InVol * 100;
                if (!float.IsNaN(d.OutVol)) SldDevOut.Value = d.OutVol * 100;
                ChkAutoUnmute.IsChecked = d.AutoUnmute;
                TxtDevNote.Text = d.Note;
                TxtDevNote.IsVisible = d.Note.Length > 0;
            }
            finally { _loading = false; }
        }

        private static void FillDeviceCombo(ComboBox cmb, List<string> list, string current)
        {
            var items = list.Count > 0 ? new List<string>(list) : new List<string>();
            if (current.Length > 0 && !items.Contains(current)) items.Insert(0, current);
            var old = cmb.ItemsSource as List<string>;
            if (old == null || !old.SequenceEqual(items)) cmb.ItemsSource = items;
            cmb.SelectedItem = items.Contains(current) ? current : null;
        }

        /// <summary>Scelta delle schede audio del server dal riquadro «Schede audio del server» (anche dal client).</summary>
        private void ServerDeviceChosen()
        {
            if (_loading) return;
            string din = CmbDevIn.SelectedItem as string ?? "";
            string dout = CmbDevOut.SelectedItem as string ?? "";
            var d = _node.DeviceState;
            if (din.Length == 0 || dout.Length == 0 || (din == d.InName && dout == d.OutName)) return;
            _devUserAt = DateTime.MinValue;
            _node.SetServerDevices(din, dout);
            TxtDevInState.Text = "cambio scheda…";
            TxtDevOutState.Text = "cambio scheda…";
        }

        private static string MuteText(int mute, float vol) =>
            (mute < 0 ? "stato sconosciuto" : mute == 1 ? "MUTE" : "attivo") + (float.IsNaN(vol) ? "" : $" · {vol * 100:F0} %");

        private void ToggleDeviceMute(bool input)
        {
            var d = _node.DeviceState;
            bool mute = (input ? d.InMute : d.OutMute) != 1;
            _devUserAt = DateTime.MinValue;
            if (_s.Role == NodeRole.Server)
            {
                DeviceMute.SetMute(input ? _s.InputDevice : _s.OutputDevice, input, mute);
                _node.RefreshDeviceState();
            }
            else _node.SetRemoteDeviceMute(input, mute);
        }

        private void SetDeviceVolume(bool input, float v)
        {
            if (_s.Role == NodeRole.Server)
            {
                DeviceMute.SetVolume(input ? _s.InputDevice : _s.OutputDevice, input, v);
                _node.RefreshDeviceState();
            }
            else _node.SetRemoteDeviceVolume(input, v);
        }

        // ================================================================= audio locale

        private void SaveVolumes()
        {
            _s.RxVolume = (int)SldRx.Value;
            _s.TxVolume = (int)SldTx.Value;
            UpdateVolumeLabels();
            _node.ApplyAudioSettings();
            _s.Save();
        }

        private void UpdateVolumeLabels()
        {
            TxtRxVol.Text = $"Volume {(int)SldRx.Value} %";
            TxtTxVol.Text = $"Volume {(int)SldTx.Value} %";
        }

        private void SaveBoosts(TextBox source)
        {
            if (_loading) return;
            int Parse(TextBox tb)
            {
                string t = (tb.Text ?? "").Replace("%", "").Trim();
                return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ? Math.Clamp(x, 0, 1000) : 0;
            }
            if (source == TxtRxBoostCompact) TxtRxBoost.Text = TxtRxBoostCompact.Text;
            _s.RxBoost = Parse(TxtRxBoost);
            _s.TxBoost = Parse(TxtTxBoost);
            TxtRxBoost.Text = _s.RxBoost.ToString(CultureInfo.InvariantCulture);
            TxtRxBoostCompact.Text = TxtRxBoost.Text;
            TxtTxBoost.Text = _s.TxBoost.ToString(CultureInfo.InvariantCulture);
            _node.ApplyAudioSettings();
            _s.Save();
        }

        private void AudioDeviceChanged(ComboBox source)
        {
            if (_loading) return;
            _loading = true;
            if (source == CmbOutCompact) CmbOut.SelectedIndex = CmbOutCompact.SelectedIndex;
            else if (source == CmbOut) CmbOutCompact.SelectedIndex = CmbOut.SelectedIndex;
            _loading = false;
            _s.InputDevice = CmbIn.SelectedItem as string ?? "";
            _s.OutputDevice = CmbOut.SelectedItem as string ?? "";
            if (CmbInCh.SelectedIndex >= 0) _s.InputChannel = CmbInCh.SelectedIndex;   // 0.6.6 (Claude)
            _s.Save();
            _node.RestartAudio();
            if (_s.Role == NodeRole.Server) _node.RefreshDeviceState();
        }

        // ================================================================= CW: pitch, cascata, decodifica

        private void OnRxSamples(short[] samples, int count)
        {
            if (!_cwActive) return;
            _spectrum.Process(samples, count);
            lock (_decLock)
            {
                _decoder.Process(samples, count);
                foreach (var d in _extraDecoders) d.Process(samples, count);
            }
        }

        private void ApplyPitchFromBox()
        {
            if (int.TryParse(TxtPitch.Text, out int p)) SetPitch(p, true);
            else TxtPitch.Text = _s.CwPitch.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Imposta il pitch (200-1000 Hz) sul decodificatore e, se richiesto, sulla radio.</summary>
        private void SetPitch(int hz, bool sendToRadio)
        {
            hz = Math.Clamp(hz, 200, 1000);
            _s.CwPitch = hz;
            _s.Save();
            TxtPitch.Text = hz.ToString(CultureInfo.InvariantCulture);
            Wf.PitchHz = hz;
            lock (_decLock) _decoder.Configure(hz, _s.CwDecodeWidth);
            if (sendToRadio) _node.SetPitch(hz);
            Wf.InvalidateVisual();
        }

        private void OnWaterfallClick(double hz)
        {
            if (hz >= 200 && hz <= 1000) { SetPitch((int)hz, true); return; }
            var existing = _decodeWindows.FirstOrDefault(w => Math.Abs(w.FrequencyHz - hz) < 40);
            if (existing != null) { existing.Activate(); return; }
            var win = new DecodeWindow(this, _node, _s, hz);
            _decodeWindows.Add(win);
            win.Closed += (_, _) => _decodeWindows.Remove(win);
            win.Show(this);
        }

        internal void AddDecoder(CwDecoder d, double hz)
        {
            lock (_decLock) _extraDecoders.Add(d);
            Wf.Markers.Add((hz, new SolidColorBrush(Color.FromRgb(255, 179, 71))));
        }

        internal void RemoveDecoder(CwDecoder d)
        {
            lock (_decLock) _extraDecoders.Remove(d);
            Wf.Markers.RemoveAll(m => Math.Abs(m.hz - d.FrequencyHz) < 1);
        }

        internal void ReconfigureDecoder(CwDecoder d, double hz, double width) { lock (_decLock) d.Configure(hz, width); }

        internal int CurrentPitch => _s.CwPitch;
        internal RigTelemetry Telemetry => _tel;

        // ================================================================= porte non aperte: il programma si spegne

        private bool _portsFailedShown;

        private async void ShowPortsFailed(string reason)
        {
            if (_portsFailedShown) return;
            _portsFailedShown = true;
            Program.LogError("SPEGNIMENTO: nessuna porta apribile dopo 20 giri · " + reason);
            var exit = new Button { Content = "Exit", MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Right };
            exit.Classes.Add("accent");
            var w = new Window
            {
                Title = "IP-TRX-CTRL",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(26),
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "Nessuna porta è apribile: io mi spengo perché non riesco a funzionare.", FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = "Per 20 giri il server e il client si sono scambiati sul broker MQTT le porte aperte con UPnP e hanno provato a collegarsi in tutti e due i versi, senza riuscirci.", FontSize = 14, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = "Motivo: " + reason, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = this.FindResource("B.Muted") as IBrush },
                        new TextBlock { Text = "Attiva UPnP almeno su uno dei due router (meglio su tutti e due), controlla che il server sia acceso, poi riavvia il programma. Ogni giro è scritto nel registro sessioni.log (Impostazioni › Apri cartella dati). Guida: Aiuto › Porte e collegamento.", FontSize = 13, TextWrapping = TextWrapping.Wrap },
                        exit
                    }
                }
            };
            exit.Click += (_, _) => w.Close();
            await w.ShowDialog(this);
            Close();
        }

        private bool _upnpPopupShown, _upnpLostShown;

        private void OnUpnpChanged()
        {
            var u = _node.Upnp;
            ToolTip.SetTip(ChipUpnp, u.State switch
            {
                UpnpState.Ok => $"UPnP attivo ({u.Method}) · IP esterno {u.ExternalIp} · controllato ogni 60 s",
                UpnpState.Missing => "UPnP non trovato sul router: clic per i dettagli",
                _ => "UPnP sul router: ricerca in corso"
            });
            // all'avvio, server o client, una finestra dice com'è UPnP
            if (u.State == UpnpState.Ok) _upnpLostShown = false;
            if (!_upnpPopupShown && u.State != UpnpState.Searching) { _upnpPopupShown = true; ShowUpnpPopup(false); }
            else if (u.State == UpnpState.Missing && u.LastOk != DateTime.MinValue && !_upnpLostShown)
            {
                _upnpLostShown = true;   // era attivo e si è perso: lo dico una volta
                ShowUpnpPopup(false);
            }
        }

        private bool _upnpPopupOpen;

        private async void ShowUpnpPopup(bool fromClick)
        {
            var u = _node.Upnp;
            if (_upnpPopupOpen || (u.State == UpnpState.Searching && !fromClick)) return;
            _upnpPopupOpen = true;
            string role = IsClient ? "client" : "server";
            string title, body;
            if (u.State == UpnpState.Ok)
            {
                title = $"UPnP attivo sul router ({role})";
                body = $"Il router risponde con {u.Method}: il programma può aprire da solo le porte. IP esterno dichiarato dal router: {u.ExternalIp}.\n\n" +
                       "Il LED verde «UPnP» in alto lampeggia finché il router continua a rispondere (controllo ogni 60 secondi).";
            }
            else if (u.State == UpnpState.Missing)
            {
                title = $"UPnP non trovato sul router ({role})";
                body = (u.LastOk != DateTime.MinValue ? "UPnP era attivo ma il router ha smesso di rispondere.\n\n" : "") +
                       (IsClient
                           ? "Il client funziona lo stesso se il server ha le porte aperte; senza UPnP però non può proporre le sue porte quando quelle del server non bastano.\n\n"
                           : "Il server userà porte locali: vanno bene dalla stessa rete locale, oppure da fuori con una DMZ o un inoltro manuale sul router.\n\n") +
                       u.Diagnosis;
            }
            else { title = "UPnP: ricerca in corso"; body = "Sto cercando il router: attendi qualche secondo."; }

            var ok = new Button { Content = "OK", MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Right };
            ok.Classes.Add("accent");
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center,
                Fill = u.State == UpnpState.Ok ? Brushes.LimeGreen : u.State == UpnpState.Missing ? this.FindResource("B.Tx") as IBrush : this.FindResource("B.Track") as IBrush };
            var w = new Window
            {
                Title = "IP-TRX-CTRL · UPnP",
                Width = 560,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(26),
                    Spacing = 12,
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { dot,
                            new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap } } },
                        new SelectableTextBlock { Text = body, FontSize = 14, TextWrapping = TextWrapping.Wrap },
                        ok
                    }
                }
            };
            ok.Click += (_, _) => w.Close();
            try { await w.ShowDialog(this); } finally { _upnpPopupOpen = false; }
        }

        // ================================================================= protezione ROS

        /// <summary>Avviso (barra lampeggiante) e finestra di blocco secondo lo stato mandato dal server.</summary>
        private void UpdateSwrProtection(RigTelemetry t)
        {
            _swrAlarm = t.TxBlocked || (t.SwrProtect && !float.IsNaN(t.Swr) && t.Swr >= t.SwrWarnAt);
            if (t.TxBlocked && !_swrBlockSeen)
            {
                _swrBlockSeen = true;
                TxtNotice.Text = $"Trasmissione bloccata: ROS {t.TxBlockedSwr:F1}. Clic sulla barra del ROS per sbloccare.";
                TxtNotice.IsVisible = true;
                ShowSwrBlocked();
            }
            else if (!t.TxBlocked && _swrBlockSeen)
            {
                _swrBlockSeen = false;
                _swrWindow?.Close();
                TxtNotice.Text = "Trasmissione sbloccata.";
            }
        }

        /// <summary>Trasmissione bloccata per ROS alto: spiega cosa è successo e permette di sbloccare.</summary>
        private async void ShowSwrBlocked()
        {
            if (_swrWindow != null) { _swrWindow.Activate(); return; }
            var t = _tel;
            string swr = float.IsNaN(t.TxBlockedSwr) ? "—" : t.TxBlockedSwr.ToString("F1", CultureInfo.InvariantCulture);
            string trip = t.SwrTripAt.ToString("F1", CultureInfo.InvariantCulture);
            var unlock = new Button { Content = "Sblocca la trasmissione", MinWidth = 170 };
            unlock.Classes.Add("accent");
            var keep = new Button { Content = "Lascia bloccata", MinWidth = 130 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { keep, unlock } };
            string who = IsClient ? "Il server ha tolto il PTT" : "Il programma ha tolto il PTT";
            var w = new Window
            {
                Title = "IP-TRX-CTRL · protezione ROS",
                Width = 560,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(26),
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = $"Trasmissione bloccata: ROS {swr}", FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, Foreground = this.FindResource("B.Tx") as IBrush },
                        new SelectableTextBlock
                        {
                            Text = $"Il ROS ha raggiunto {swr} (soglia di blocco {trip}). {who} e fermato messaggi WAV e CW: la radio non trasmette finché non sblocchi.\n\n"
                                 + "Prima di sbloccare controlla antenna, cavo e connettori, l'accordatore e che la frequenza sia nella banda dell'antenna.",
                            FontSize = 14, TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock { Text = "Soglie e attivazione: Impostazioni › Radio (server) › Protezione ROS. Ogni blocco è scritto in sessioni.log.", FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = this.FindResource("B.Muted") as IBrush },
                        buttons
                    }
                }
            };
            unlock.Click += (_, _) => { _node.UnlockSwr(); w.Close(); };
            keep.Click += (_, _) => w.Close();
            w.Closed += (_, _) => _swrWindow = null;
            _swrWindow = w;
            if (IsVisible) await w.ShowDialog(this); else w.Show();
        }

        private string _versionShown = "";

        /// <summary>Versione dell'altro PC non compatibile o vecchia: finestra (una volta per collegamento uguale).</summary>
        private async void ShowVersionWarning(string text, bool compatible)
        {
            if (_versionShown == text) return;
            _versionShown = text;
            var ok = new Button { Content = "OK", MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Right };
            ok.Classes.Add("accent");
            var w = new Window
            {
                Title = "IP-TRX-CTRL · versioni",
                Width = 560,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(26),
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = compatible ? "L'altro PC ha una versione più vecchia" : "Versioni non compatibili", FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                        new SelectableTextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = $"Questo PC: IP-TRX-CTRL {AppVersion.Text}. Tabella delle versioni compatibili: Aiuto › Versioni compatibili.", FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = this.FindResource("B.Muted") as IBrush },
                        ok
                    }
                }
            };
            ok.Click += (_, _) => w.Close();
            await w.ShowDialog(this);
        }

        private bool _unreachableShown;

        /// <summary>Server: avviso (non blocca) quando da internet le porte non sono raggiungibili.</summary>
        private async void ShowPortsUnreachable(string text)
        {
            if (_unreachableShown) return;
            _unreachableShown = true;
            var ok = new Button { Content = "Ho capito", MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Right };
            ok.Classes.Add("accent");
            var w = new Window
            {
                Title = "IP-TRX-CTRL",
                Width = 560,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(26),
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = "Da fuori casa questo server non è raggiungibile", FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                        new SelectableTextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = "Il dettaglio è nel registro sessioni.log (Impostazioni › Apri cartella dati). Guida: Aiuto › Porte e collegamento.", FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = this.FindResource("B.Muted") as IBrush },
                        ok
                    }
                }
            };
            ok.Click += (_, _) => w.Close();
            if (IsVisible) await w.ShowDialog(this); else w.Show();
        }

        // ================================================================= varie

        private void ShowServerFallback(string? code)
        {
            if (_s.Role != NodeRole.Server || code == null) { PanelFallbackServer.IsVisible = false; return; }
            TxtFallbackCode.Text = code;
            PanelFallbackServer.IsVisible = true;
        }
    }
}
