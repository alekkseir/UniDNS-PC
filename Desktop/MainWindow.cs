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
    sealed record Palette(SolidColorBrush Night, SolidColorBrush Card, SolidColorBrush Side,
        SolidColorBrush Soft, SolidColorBrush Mint, SolidColorBrush Lavender, SolidColorBrush Ink,
        SolidColorBrush Muted, SolidColorBrush Text, SolidColorBrush Warn, SolidColorBrush Power);
    static readonly Palette Dark=new(Paint("#0D121E"),Paint("#192235"),Paint("#121A29"),Paint("#26334A"),
        Paint("#66E5C3"),Paint("#B7AEFF"),Paint("#101826"),Paint("#ABB8CD"),Paint("#F0F4FA"),Paint("#FFBE99"),Paint("#173D41"));
    static readonly Palette Light=new(Paint("#F0F4FA"),Paint("#FFFFFF"),Paint("#E7EDF6"),Paint("#DBE5F3"),
        Paint("#006B59"),Paint("#5944AE"),Paint("#FFFFFF"),Paint("#475972"),Paint("#142238"),Paint("#A33B0C"),Paint("#CFF5EB"));
    Palette Colors => prefs.Light ? Light : Dark;
    SolidColorBrush Night=>Colors.Night;
    SolidColorBrush Card=>Colors.Card;
    SolidColorBrush Side=>Colors.Side;
    SolidColorBrush Soft=>Colors.Soft;
    SolidColorBrush Mint=>Colors.Mint;
    SolidColorBrush Lavender=>Colors.Lavender;
    SolidColorBrush Ink=>Colors.Ink;
    SolidColorBrush Muted=>Colors.Muted;
    SolidColorBrush Text=>Colors.Text;
    SolidColorBrush Warn=>Colors.Warn;
    SolidColorBrush ActivePower=>Colors.Power;
    readonly Journal journal = new();
    readonly Forms.NotifyIcon tray = new();
    readonly Drawing.Icon icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"UniDNS-PC","smart-dns.json");
    Preferences prefs = new();
    Session? session;
    CancellationTokenSource? cancel;
    Task? work;
    int page;
    bool exiting, closing, busy, names, previousRecording;
    StackPanel? editor;
    bool Running => work is { IsCompleted:false };
    string T(string en, string ru) => prefs.Russian ? ru : en;
    string[] Pages => [T("Connection","Подключение"),T("DNS servers","Серверы DNS"),T("Diagnostics","Диагностика")];
    TextBlock status = null!, help = null!, server = null!, queries = null!, switches = null!, net = null!,
        stats = null!, logPreview = null!, recording = null!;
    Border power = null!;
    Button toggle = null!, check = null!;


    static SolidColorBrush Paint(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    TextBlock Label(string s, double size = 14, Brush? color = null, bool bold = false) => new()
    {
        Text = s, Foreground = color ?? Text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };
    static T Add<T>(Panel panel,T element) where T:UIElement { panel.Children.Add(element); return element; }
    static StackPanel Stack(Panel owner, int gap = 0, bool row = false) =>
        Add(owner,new StackPanel { Orientation = row ? Orientation.Horizontal : Orientation.Vertical, Margin = new Thickness(0,gap,0,0) });
    Border Box(UIElement child, Brush? bg = null, double pad = 18, double radius = 16) => new()
    { Background = bg ?? Card, Padding = new Thickness(pad), CornerRadius = new CornerRadius(radius), Child = child };
    StackPanel PanelCard(Panel owner, int top = 14)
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
    Button Btn(string title, Action run, Brush? bg = null, Brush? fg = null, double size = 14)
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
            var legacy=Path.Combine(Path.GetDirectoryName(file)!,"preferences.json");
            if (File.Exists(file))
            {
                prefs=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file))!.Copy();
                settingsLoaded=true;
            }
            else if (File.Exists(legacy))
                prefs=Preferences.Upgrade(JsonSerializer.Deserialize<Preferences>(File.ReadAllText(legacy))!);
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
            if (!Running && RecoveryPending())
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
        Background=Night; Foreground=Text;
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
        Add(foot,Btn(prefs.Light ? T("Dark theme","Тёмная тема") : T("Light theme","Светлая тема"),()=>
        {
            if (busy) return;
            prefs.Light=!prefs.Light;
            Save();
            Render();
        },Soft,Text)).Margin=new Thickness(0,0,0,10);
        Add(foot, Btn(T("Restore DNS","Вернуть DNS"),Restore,Soft,Lavender));
        Add(Stack(foot,18),Label("UniDNS PC   ·   0.3.4 α",13,Muted)).HorizontalAlignment = HorizontalAlignment.Center;
        var nav = Add(side,new StackPanel { Margin = new Thickness(14,24,14,0) });
        var brand = Stack(nav,0,true);
        var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        Add(brand,new Image { Source = image, Width = 42, Height = 42, Margin = new Thickness(6,0,10,0) });
        Add(brand,Label("UniDNS",25,Text,true));
        string[] glyphs = ["\uE968","\uE774","\uE9D9"];
        for (int i=0;i<3;i++)
        {
            int target=i;
            var button = Btn("",() => { if (!busy) { page=target; Render(); } },i==page ? Soft : Brushes.Transparent);
            var contents = new StackPanel { Orientation=Orientation.Horizontal, Width=154 };
            Add(contents,Label(glyphs[i],18,i==page?Mint:Muted)).FontFamily = new FontFamily("Segoe MDL2 Assets");
            Add(contents,Label(Pages[i],15,i==page?Mint:Muted,true)).Margin = new Thickness(12,0,0,0);
            button.Content = contents;
            button.Height = 48;
            Add(Stack(nav,i==0?38:6),button);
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
        if (page == 0) Overview(main);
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
        power = Box(glyph,ActivePower,0,80);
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
        server = Stat(T("Active server","Активный сервер"));
        server.FontSize=16;
        server.TextTrimming=TextTrimming.CharacterEllipsis;
        server.TextWrapping=TextWrapping.NoWrap;
        queries = Stat(T("Queries","Запросы"));
        switches = Stat(T("Switches","Смены DNS"));
        StartupPanel(main);
        QualityPanel(main);
        net = Add(Stack(main,16),Label("",13,Muted));
    }

    ProviderScore[] preview=[];
    ProviderScore[]? shown;
    StackPanel results=null!;
    TextBlock summary=null!, countdown=null!;
    CheckBox autoQuality=null!;
    bool testing,testingDns;
    Button dnsTest=null!;

    void QualityPanel(Panel main)
    {
        var services=PanelCard(main);
        check=Btn(T("Check sites","Проверить"),CheckSites,Soft,Mint);
        dnsTest=Btn(T("DNS test","Тест DNS"),TestAddresses,Soft,Lavender,13);
        var buttons=new StackPanel { Orientation=Orientation.Horizontal };
        Add(buttons,dnsTest); Add(buttons,Space(check));
        Add(Line(services,buttons),Label(T("AI services","ИИ-сервисы"),18,Text,true));
        autoQuality=Add(Stack(services,12),new CheckBox
        {
            Content=T("Automatically choose DNS by site response","Автоподбор DNS по отклику сайтов"),
            Foreground=Text,IsChecked=prefs.AutoQuality,FontSize=14
        });
        autoQuality.Click+=(_,_)=>{ prefs.AutoQuality=autoQuality.IsChecked==true; Save(); };
        Add(Stack(services,7),Label(T("Checks the active DNS every 2 minutes and all servers on connection and every 5 minutes.",
            "Активный DNS проверяется каждые 2 минуты, вся очередь при подключении и каждые 5 минут."),13,Muted));
        if (prefs.GeminiHost!="") Add(Stack(services,7),Label("Gemini · "+prefs.GeminiHost,13,Mint,true));
        countdown=Add(Stack(services,8),Label("",13,Muted,true));
        summary=Add(Stack(services,10),Label("",14,Lavender,true));
        results=Stack(services,8);
        shown=null;
        Add(Stack(services,12),Label(T("Click a highlighted DNS name to switch the shared DNS. Check sites resumes selection. A 200 response may still hide restrictions. Sign-in is not tested.",
            "Нажми на выделенное имя DNS, чтобы сменить общий сервер. «Проверить» возобновит подбор. Даже при 200 возможны ограничения. Вход в аккаунт не проверяется."),13,Muted));
    }

    void UpdateQuality(bool active,string current)
    {
        autoQuality.IsEnabled=!Running && !busy;
        bool pending=testing || Running && session!.Reviewing;
        check.IsEnabled=!busy && !pending && (prefs.Hosts.Count>0 || prefs.AiOnly) && (!Running || active);
        dnsTest.IsEnabled=check.IsEnabled;
        dnsTest.Content=testingDns ? T("Testing…","Проверка…") : T("DNS test","Тест DNS");
        check.Content=pending ? T("Checking…","Проверка…") : T("Check sites","Проверить");
        var scores=Running ? session!.Comparison : preview;
        int count=scores.FirstOrDefault(x=>x.Server==current)?.Good ?? 0;
        int total=prefs.GeminiHost==""?3:2;
        countdown.Visibility=Visibility.Collapsed;
        if (active && prefs.AutoQuality && !pending && session is {ManualChoice:false} live)
        {
            var next=live.Schedule;
            var now=Environment.TickCount64;
            string Time(long end)
            {
                long sec=Math.Max(0,(end-now+999)/1000);
                return $"{sec/60}:{sec%60:00}";
            }
            countdown.Text=T($"Next check in {Time(next.Next)}   ·   All servers in {Time(next.All)}",
                $"Проверка через {Time(next.Next)}   ·   Все серверы через {Time(next.All)}");
            countdown.Visibility=Visibility.Visible;
        }
        bool canChoose=active && !pending && !busy;
        string message=pending?T("Checking pages…","Проверяем страницы…"):
            scores.Length==0?T("Compare DNS for ChatGPT, Claude and Gemini","Сравни DNS для ChatGPT, Claude и Gemini"):
            !active?T("Preview only · Windows DNS is unchanged","Предпросмотр · DNS Windows не менялся"):
            session?.ManualChoice==true?T($"Manual DNS · {current} · Check sites to resume selection",$"Выбран вручную · {current} · «Проверить» вернёт подбор"):
            scores.All(x=>x.Good==0)?T("No suitable pages found. Keeping the current DNS.","Подходящих страниц нет. Оставляем текущий DNS."):
            T($"{current} · Pages without detected errors: {count}/{total}",$"{current} · Страниц без обнаруженных ошибок: {count} из {total}");
        summary.Text=message;
        if (shown==scores && shownActive==current && shownChoice==canChoose) return;
        shown=scores;
        shownActive=current;
        shownChoice=canChoose;
        results.Children.Clear();
        if (scores.Length==0) return;
        var grid=Add(results,new Grid());
        foreach (double width in new[]{1.45,1,1,1,.76})
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(width,GridUnitType.Star) });
        void Cell(int row,int col,string value,Brush color,string? tip=null)
        {
            var cell=Label(value,13,color,row==0 || col==0);
            cell.Margin=new Thickness(0,5,6,5);
            cell.ToolTip=tip;
            Grid.SetRow(cell,row); Grid.SetColumn(cell,col); Add(grid,cell);
        }
        grid.RowDefinitions.Add(new RowDefinition());
        Cell(0,0,"DNS",Muted); Cell(0,1,"ChatGPT",Muted); Cell(0,2,"Claude",Muted); Cell(0,3,"Gemini",Muted); Cell(0,4,T("Updated","Обновлено"),Muted);
        int row=0;
        foreach (var score in scores)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            row++;
            Cell(row,4,score.Updated.LocalDateTime.ToString("HH:mm:ss"),Muted,score.Updated.LocalDateTime.ToString("G"));
            bool selected=active && score.Server==current;
            if (canChoose && !selected && score.Sites.Any(s=>s.Code>0))
            {
                var choose=Btn(score.Server,()=>{ session?.Choose(score.Server); Refresh(); },Brushes.Transparent,Lavender,13);
                choose.Content=Label(score.Server,13,Lavender,true);
                choose.HorizontalAlignment=HorizontalAlignment.Left;
                choose.ToolTip=T("Use until the next check or DNS failure","До ручной проверки или сбоя DNS");
                Grid.SetRow(choose,row);
                Add(grid,choose);
            }
            else Cell(row,0,(selected?"● ":"")+score.Server,selected?Mint:Text);
            for (int i=0;i<score.Sites.Length;i++)
            {
                var item=score.Sites[i];
                string unit=T("ms","мс");
                if (item.Error=="pin") { Cell(row,i+1,"—",Muted,"Gemini · "+prefs.GeminiHost); continue; }
                string value=item.Good?$"{item.Code} · {item.Total} {unit}":item.Summary(prefs.Russian);
                string status=item.Code==0?"":$"HTTP {item.Code} · ";
                Cell(row,i+1,value,item.Good && !item.Slow?Lavender:Warn,$"{status}DNS {item.DnsMs} {unit} · HTTPS {item.WebMs} {unit}");
            }
        }
    }
    bool shownChoice;
    string shownActive="";

    void Refresh()
    {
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

        int wait = (int)Math.Max(0,((session?.Next ?? 0)-Environment.TickCount64+999)/1000);
        status.Text = phase switch
        {
            Phase.Active when prefs.Hosts.Count==0 => T("Public DNS is active","Публичный DNS активен"),
            Phase.Active => T("Smart DNS is active","Smart DNS активен"),
            Phase.Starting => T("Preparing DNS…","Подготовка DNS…"),
            Phase.Checking => T("Checking servers…","Проверка серверов…"),
            Phase.Waiting => T("Waiting for a network","Ожидание сети"),
            Phase.Fallback or Phase.Recovering => T("Using Windows DNS","Используется DNS Windows"),
            Phase.Stopping => T("Restoring DNS…","Возврат настроек DNS…"),
            Phase.Conflict => T("Local DNS unavailable","Локальный DNS недоступен"),
            Phase.Consent => T("Connection cancelled","Подключение отменено"),
            Phase.Restore => T("Check DNS settings","Проверь настройки DNS"),
            Phase.Failure => T("Could not connect","Не удалось подключиться"),
            _ when prefs.Hosts.Count==0 && !prefs.AiOnly => T("Add a DNS server","Добавь сервер DNS"),
            _ => T("Ready to connect","Готово к подключению")
        };
        help.Text = phase switch
        {
            Phase.Waiting => T("Connect to Wi-Fi or Ethernet with an IPv4 default route.","Подключись к Wi-Fi или Ethernet с основным маршрутом IPv4."),
            Phase.Fallback => T($"Smart DNS unavailable. Next check in {wait} s.",$"Smart DNS недоступен. Повтор через {wait} с."),
            Phase.Recovering => T("First check passed. Confirming recovery…","Первая проверка прошла. Проверяем ещё раз…"),
            Phase.Conflict => T("Check port 53 and other DNS apps. ","Проверь порт 53 и другие DNS-приложения. ") + session?.Detail,
            Phase.Restore or Phase.Failure => T("Use Restore DNS and check adapter settings. ","Нажми «Вернуть DNS» и проверь параметры адаптера. ") + session?.Detail,
            _ when prefs.Hosts.Count==0 && !prefs.AiOnly => T("Open DNS servers to build your queue.","Открой «Серверы DNS» и добавь сервер в очередь."),
            _ when prefs.AiOnly => prefs.Hosts.Count==0 ? T("Public DNS over HTTPS only.","Только публичные DNS через HTTPS.") :
                T("Smart DNS for AI. Other domains use public DNS over HTTPS.","Smart DNS для ИИ. Другие домены используют публичный DNS через HTTPS."),
            _ when prefs.GeminiHost!="" => T($"Gemini uses {prefs.GeminiHost}. Other sites use the shared DNS.",$"Gemini использует {prefs.GeminiHost}. Остальные сайты используют общий DNS."),
            _ => T("One queue for all Windows DNS queries on the main adapter. No VPN or account required.",
                "Единая очередь для всех DNS-запросов Windows на основном адаптере. VPN и аккаунт не нужны.")
        };
        server.Text = active ? s?.Smart ?? "—" : "Windows";
        server.ToolTip=server.Text;
        UpdateQuality(active,server.Text);
        queries.Text = (s?.Requests ?? 0).ToString("N0");
        switches.Text = (s?.Switches ?? 0).ToString();

        net.Text = (Running ? session?.Network + "     ·     " : "") + T("Priority   ","Приоритет   ") +
            (prefs.Hosts.Count == 0 ? (prefs.AiOnly ? T("Public DNS","Публичный DNS") : T("Off","Выкл.")) : string.Join("  →  ",prefs.Hosts));
    }
}
