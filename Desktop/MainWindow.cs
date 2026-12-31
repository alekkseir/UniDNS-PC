using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using System.Text.Json;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using Button = System.Windows.Controls.Button;

namespace UniDNS;

internal sealed partial class MainWindow : Window
{
    static readonly SolidColorBrush Night = Paint("#0D121E"), Card = Paint("#192235"), Side = Paint("#121A29"),
        Soft = Paint("#26334A"), Mint = Paint("#66E5C3"), Lavender = Paint("#B7AEFF"), Ink = Paint("#101826"),
        Muted = Paint("#ABB8CD"), Text = Paint("#F0F4FA"), Warn = Paint("#FFBE99");
    static readonly SolidColorBrush ActivePower = Paint("#173D41");
    readonly Journal journal = new();
    readonly Forms.NotifyIcon tray = new();
    readonly Drawing.Icon icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"UniDNS-PC","preferences.json");
    Preferences prefs = new();
    Session? session;
    CancellationTokenSource? cancel;
    Task? work;
    int page=3;
    VpnSession? vpn;
    bool VpnRunning => Running && vpn!=null;
    bool exiting, closing, busy, names, previousRecording;
    StackPanel? editor;
    bool Running => work is { IsCompleted:false };
    string T(string en, string ru) => prefs.Russian ? ru : en;
    string[] Pages => [T("DNS mode","Режим DNS"),T("DNS servers","Серверы DNS"),T("Diagnostics","Диагностика"),"VPN"];
    TextBlock status = null!, help = null!, server = null!, queries = null!, switches = null!, net = null!,
        site1 = null!, site2 = null!, site3 = null!, stats = null!, logPreview = null!, recording = null!;
    Border power = null!;
    Button toggle = null!, check = null!;
    readonly string[] siteValues = ["—","—","—"];

    static SolidColorBrush Paint(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static TextBlock Label(string s, double size = 14, Brush? color = null, bool bold = false) => new()
    {
        Text = s, Foreground = color ?? Text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };
    static T Add<T>(Panel panel,T element) where T:UIElement { panel.Children.Add(element); return element; }
    static StackPanel Stack(Panel owner, int gap = 0, bool row = false) =>
        Add(owner,new StackPanel { Orientation = row ? Orientation.Horizontal : Orientation.Vertical, Margin = new Thickness(0,gap,0,0) });
    static Border Box(UIElement child, Brush? bg = null, double pad = 18, double radius = 16) => new()
    { Background = bg ?? Card, Padding = new Thickness(pad), CornerRadius = new CornerRadius(radius), Child = child };
    static StackPanel PanelCard(Panel owner, int top = 14)
    {
        var panel = new StackPanel();
        var box = Box(panel,Card,20);
        box.Margin = new Thickness(0,top,0,0);
        Add(owner,box);
        return panel;
    }
    static DockPanel Line(Panel owner, UIElement right, int gap = 0)
    {
        var row = Add(owner,new DockPanel { Margin = new Thickness(0,gap,0,0) });
        DockPanel.SetDock(right,Dock.Right);
        row.Children.Add(right);
        return row;
    }
    static Button Btn(string title, Action run, Brush? bg = null, Brush? fg = null, double size = 14)
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));
        frame.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(BackgroundProperty));
        frame.SetValue(Border.PaddingProperty,new Thickness(13,9,13,9));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        frame.AppendChild(presenter);
        var button = new Button { Content = title, Cursor = Cursors.Hand, FontSize = size, FontWeight = FontWeights.SemiBold,
            Background = bg ?? Soft, Foreground = fg ?? Text, VerticalAlignment = VerticalAlignment.Center,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = frame } };
        button.Click += (_,_) => run();
        button.MouseEnter += (_,_) => button.Opacity = .78;
        button.MouseLeave += (_,_) => button.Opacity = button.IsEnabled ? 1 : .45;
        button.IsEnabledChanged += (_,_) => button.Opacity = button.IsEnabled ? 1 : .45;
        return button;
    }
    static Button Space(Button b, int n = 6) { b.Margin = new Thickness(n,0,0,0); return b; }

    public MainWindow()
    {
        Title = "UniDNS";
        Width = Math.Min(1040,SystemParameters.WorkArea.Width);
        Height = Math.Min(790,SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(870,Width);
        MinHeight = Math.Min(580,Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Night; Foreground = Text; FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        try
        {
            if (File.Exists(file)) prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file))!.Copy();
        }
        catch { prefs = new(); }
        tray.Icon = icon;
        tray.Text = "UniDNS";
        tray.DoubleClick += (_,_) => Dispatcher.Invoke(ShowWindow);
        tray.Visible = true;
        StateChanged += (_,_) => { if (WindowState == WindowState.Minimized) Hide(); };
        Closing += (_,e) =>
        {
            if (exiting) return;
            e.Cancel = true;
            if (closing) return;
            if (Running) ToTray();
            else ExitApp();
        };
        Closed += (_,_) => { timer.Stop(); tray.Visible = false; tray.Dispose(); icon.Dispose(); };
        timer.Tick += (_,_) => Refresh();
        timer.Start();
        Render();
        Loaded += (_,_) =>
        {
            if (Environment.GetCommandLineArgs().Contains("--ui-test")) return;
            bool pending;
            try { pending = new WindowsDns().Load().Count > 0; }
            catch { pending = true; }
            if (pending)
                MessageBox.Show(this,T("A DNS backup exists. If UniDNS is not already running, click Restore DNS.",
                    "Есть резервная копия DNS. Если UniDNS не запущен, нажми «Вернуть DNS»."),"UniDNS");
        };
    }

    void ShowWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    void ToTray()
    {
        Hide();
        tray.ShowBalloonTip(2200,"UniDNS",T("Running in the tray. Choose Exit to disconnect.","Работает в трее. Для отключения выбери «Выход»."),Forms.ToolTipIcon.Info);
    }

    async void ExitApp()
    {
        if (closing) return;
        closing = true;
        await Stop();
        exiting = true;
        _ = Dispatcher.BeginInvoke(() => Close());
    }

    async Task Stop()
    {
        cancel?.Cancel();
        if (work != null) await work;
    }

    void Render()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("Open UniDNS","Открыть UniDNS"),null,(_,_) => Dispatcher.Invoke(ShowWindow));
        menu.Items.Add(T("Disconnect","Отключить"),null,(_,_) => Dispatcher.Invoke(() => cancel?.Cancel()));
        menu.Items.Add(T("Exit","Выход"),null,(_,_) => Dispatcher.Invoke(ExitApp));
        tray.ContextMenuStrip?.Dispose();
        tray.ContextMenuStrip = menu;
        var root = new DockPanel();
        var side = new DockPanel { Width = 216, Background = Side };
        DockPanel.SetDock(side,Dock.Left);
        Add(root,side);
        var foot = new StackPanel { Margin = new Thickness(17,0,17,22) };
        DockPanel.SetDock(foot,Dock.Bottom); Add(side,foot);
        Add(foot, Btn(T("Restore DNS","Вернуть DNS"),Restore,Soft,Lavender));
        Add(Stack(foot,18),Label("UniDNS PC   ·   0.2.0 α",13,Muted)).HorizontalAlignment = HorizontalAlignment.Center;
        var nav = Add(side,new StackPanel { Margin = new Thickness(14,24,14,0) });
        var brand = Stack(nav,0,true);
        var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        Add(brand,new Image { Source = image, Width = 42, Height = 42, Margin = new Thickness(6,0,10,0) });
        Add(brand,Label("UniDNS",25,Text,true));
        string[] glyphs = ["\uE968","\uE774","\uE9D9","\uE72E"];
        foreach (int i in new[]{3,0,1,2})
        {
            int target=i;
            var button = Btn("",() => { if (!busy) { page=target; Render(); } },i==page ? Soft : Brushes.Transparent);
            var contents = new StackPanel { Orientation=Orientation.Horizontal, Width=154 };
            Add(contents,Label(glyphs[i],18,i==page?Mint:Muted)).FontFamily = new FontFamily("Segoe MDL2 Assets");
            Add(contents,Label(Pages[i],15,i==page?Mint:Muted,true)).Margin = new Thickness(12,0,0,0);
            button.Content = contents;
            button.Height = 48;
            Add(Stack(nav,i==3?38:6),button);
        }
        var body = Add(root,new DockPanel { Margin = new Thickness(27,22,22,16) });
        var langs = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var ru in new[]{false,true})
        {
            bool selected = prefs.Russian == ru;
            Add(langs,Space(Btn(ru?"RU":"EN",() =>
            {
                if (!busy && !selected) { prefs.Russian = ru; Save(); Render(); }
            },selected ? Lavender : Side,selected ? Ink : Muted)));
        }
        var header = new DockPanel { Margin = new Thickness(0,0,14,18) };
        DockPanel.SetDock(header,Dock.Top); Add(body,header);
        DockPanel.SetDock(langs,Dock.Right); Add(header,langs);
        Add(header,Label(Pages[page],26,Text,true));
        var main = new StackPanel { Margin = new Thickness(0,0,12,10) };
        Add(body,new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = main });
        if (page == 3) VpnPage(main);
        else if (page == 0) Overview(main);
        else if (page == 1) Servers(main);
        else Diagnostics(main);
        Content = root;
        Refresh();
    }

    void Overview(Panel main)
    {
        var hero = PanelCard(main,0);
        var row = Add(hero,new DockPanel());
        var glyph = Label("\uE7E8",52,Mint);
        glyph.FontFamily = new FontFamily("Segoe MDL2 Assets");
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        power = Box(glyph,Paint("#173D41"),0,80);
        power.Width = power.Height = 132;
        power.BorderThickness = new Thickness(2);
        power.Cursor = Cursors.Hand;
        power.Margin = new Thickness(10,12,29,12);
        power.Effect = new DropShadowEffect { BlurRadius = 30, Opacity=.18, Color=Mint.Color, ShadowDepth=0 };
        power.MouseLeftButtonUp += (_,_) => Toggle();
        DockPanel.SetDock(power,Dock.Left); Add(row,power);
        var copy = Stack(row);
        copy.VerticalAlignment = VerticalAlignment.Center;
        status = Add(copy,Label("",22,Mint,true));
        help = Add(Stack(copy,7),Label("",14,Muted));
        toggle = Add(Stack(copy,15),Btn("",Toggle,Mint,Ink,15));
        toggle.Width=192; toggle.HorizontalAlignment=HorizontalAlignment.Left;
        var numbers = Add(main,new UniformGrid { Columns=3, Margin = new Thickness(-5,9,-5,-5) });
        TextBlock Stat(string title)
        {
            var col = new StackPanel();
            Add(col,Label(title,13,Muted,true));
            var value = Add(Stack(col,6),Label("—",21,Text,true));
            Add(numbers,Box(col)).Margin = new Thickness(5);
            return value;
        }
        server = Stat(T("Public resolver","Публичный DNS"));
        queries = Stat(T("Queries","Запросы"));
        switches = Stat(T("Switches","Смены DNS"));
        var services = PanelCard(main);
        check = Btn(T("Check sites","Проверить"),CheckSites,Soft,Mint);
        Add(Line(services,check),Label(T("AI services","ИИ-сервисы"),18,Text,true));
        TextBlock Site(string title)
        {
            var value = Label("—",14,Lavender,true);
            Add(Line(services,value,15),Label(title,15));
            return value;
        }
        site1 = Site("ChatGPT"); site2 = Site("Claude"); site3 = Site("Gemini");
        Add(Stack(services,18),Label(T("Checks use the saved rules even while disconnected. They do not verify account access.",
            "Проверка использует сохранённые правила даже без подключения. Вход в аккаунт не проверяется."),13,Muted));
        net = Add(Stack(main,16),Label("",13,Muted));
    }

    void Refresh()
    {
        if (page==3) { RefreshVpn(); return; }
        var phase = session?.State ?? Phase.Off;
        var s = session?.Stats;
        if (page == 2)
        {
            if (previousRecording != journal.Recording) { names=false; Render(); return; }
            UpdateLogs(s);
            return;
        }
        if (page != 0) return;
        bool active = phase == Phase.Active;
        bool issue = phase is Phase.Conflict or Phase.Failure or Phase.Restore or Phase.Fallback;
        var accent = active ? Mint : issue ? Warn : Lavender;
        power.BorderBrush = status.Foreground = ((TextBlock)power.Child).Foreground = accent;
        power.Background = active ? ActivePower : Soft;
        toggle.Content = Running ? T("Disconnect","Отключить") : T("Connect","Подключить");
        toggle.Background = Running ? Soft : Mint;
        toggle.Foreground = Running ? Text : Ink;
        toggle.IsEnabled = !busy && phase != Phase.Stopping;
        check.IsEnabled = !busy && !VpnRunning;
        int wait = (int)Math.Max(0,((session?.Next ?? 0)-Environment.TickCount64+999)/1000);
        status.Text = phase switch
        {
            Phase.Active => T("DNS is active","DNS активен"),
            Phase.Starting => T("Preparing DNS…","Подготовка DNS…"),
            Phase.Checking => T("Checking servers…","Проверка серверов…"),
            Phase.Waiting => T("Waiting for a network","Ожидание сети"),
            Phase.Fallback or Phase.Recovering => T("Using Windows DNS","Используется DNS Windows"),
            Phase.Stopping => T("Restoring DNS…","Возврат настроек DNS…"),
            Phase.Conflict => T("Local DNS unavailable","Локальный DNS недоступен"),
            Phase.Consent => T("Connection cancelled","Подключение отменено"),
            Phase.Restore => T("Check DNS settings","Проверь настройки DNS"),
            Phase.Failure => T("Could not connect","Не удалось подключиться"),
            _ => T("Ready to connect","Готово к подключению")
        };
        help.Text = phase switch
        {
            Phase.Waiting => T("Connect to Wi-Fi or Ethernet with an IPv4 default route.","Подключись к Wi-Fi или Ethernet с основным маршрутом IPv4."),
            Phase.Fallback => T($"Public resolvers unavailable. Next check in {wait} s.",$"Нет ответа от DNS. Повтор через {wait} с."),
            Phase.Recovering => T("First check passed. Confirming recovery…","Первая проверка прошла. Проверяем ещё раз…"),
            Phase.Conflict => T("Check port 53 and other DNS apps. ","Проверь порт 53 и другие DNS-приложения. ") + session?.Detail,
            Phase.Restore or Phase.Failure => T("Use Restore DNS and check adapter settings. ","Нажми «Вернуть DNS» и проверь параметры адаптера. ") + session?.Detail,
            _ => T("Only DNS queries go through UniDNS. Other traffic stays on your connection.",
                "UniDNS обрабатывает только DNS-запросы. Остальной трафик идёт через твою сеть.")
        };
        if (VpnRunning)
        {
            status.Text=T("VPN mode is running","Работает режим VPN");
            help.Text=T("Disconnect VPN before using DNS mode.","Перед включением DNS отключи VPN.");
        }
        server.Text = active ? s?.Public ?? "—" : "Windows";
        queries.Text = (s?.Requests ?? 0).ToString("N0");
        switches.Text = (s?.Switches ?? 0).ToString();
        site1.Text=siteValues[0]; site2.Text=siteValues[1]; site3.Text=siteValues[2];
        net.Text = (Running ? session?.Network + "     ·     " : "") + "Smart DNS   " +
            (prefs.Hosts.Count == 0 ? T("Off","Выкл.") : string.Join("  →  ",prefs.Hosts));
    }
}
