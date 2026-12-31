using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace UniDNS;

internal sealed partial class MainWindow
{
    TextBlock vpnState=null!,vpnInfo=null!,ip=null!,country=null!,latency=null!;
    Button connect=null!,vpnCheck=null!;
    StackPanel profileEditor=null!;
    readonly string[] vpnResults=["—","—","—"];
    readonly TextBlock[] vpnLabels=new TextBlock[3];

    string VpnStatus(string code)=>code switch
    {
        "UP"=>T("VPN connected","VPN подключён"),
        "UNVERIFIED"=>T("Exit IP unconfirmed","Внешний IP не подтверждён"),
        "START"=>T("Starting WireGuard…","Запуск WireGuard…"),
        "WAIT"=>T("Waiting for handshake…","Ожидание ответа VPN…"),
        "RETRY"=>T("No handshake · retrying","Нет ответа · повторяем"),
        "STOP"=>T("Disconnecting…","Отключение…"),
        "PENDING"=>T("Recovery needed","Нужно восстановление"),
        "MISSING"=>T("Install WireGuard first","Сначала установи WireGuard"),
        "BUSY"=>T("Another tunnel exists","Есть другой туннель"),
        "DELETED"=>T("Profile missing","Профиль не найден"),
        "CANCEL"=>T("Cancelled","Отменено"),
        "LOST"=>T("Tunnel stopped","Туннель остановлен"),
        "ROUTES"=>T("Full tunnel required","Нужен полный туннель"),
        "FAILED"=>T("VPN error","Ошибка VPN"),
        _=>T("VPN disconnected","VPN отключён")
    };

    void Launch(string target)
    {
        try { Process.Start(new ProcessStartInfo(target){ UseShellExecute=true }); }
        catch { Info(T("Could not open this item.","Не удалось открыть.")); }
    }

    void VpnPage(Panel main)
    {
        var hero=PanelCard(main,0);
        connect=Btn("",ToggleVpn,Mint,Ink,15);
        connect.MinWidth=145;
        vpnState=Add(Line(hero,connect),Label("",23,Mint,true));
        vpnInfo=Add(Stack(hero,9),Label("",14,Muted));
        var values=Add(hero,new UniformGrid { Columns=3,Margin=new Thickness(0,20,0,0) });
        TextBlock Stat(string caption)
        {
            var col=Stack(values);
            Add(col,Label(caption,13,Muted));
            return Add(Stack(col,4),Label("—",17,Text,true));
        }
        ip=Stat(T("Exit IPv4","Внешний IPv4"));
        country=Stat(T("Exit country","Страна выхода"));
        latency=Stat(T("HTTPS check","Проверка HTTPS"));
        if (WireGuardHost.Pending!=null && !Running)
            Add(Line(hero,Btn(T("Recover VPN","Отключить VPN"),RecoverVpn,Soft,Warn),15),
                Label(T("An earlier tunnel may still be active.","Прошлый туннель мог остаться активным."),14,Warn));

        profileEditor=PanelCard(main);
        bool has=prefs.Profiles.Count>0;
        var add=Btn(T("Import .conf","Импорт .conf"),ImportVpn,Soft,Mint);
        add.IsEnabled=prefs.Profiles.Count<8;
        Add(Line(profileEditor,add),Label(has?T("VPN profiles","Профили VPN"):T("First connection","Первое подключение"),18,Text,true));
        foreach (var p in prefs.Profiles)
        {
            bool selected=p==prefs.Profiles[0];
            var controls=new StackPanel { Orientation=Orientation.Horizontal };
            if (!selected) Add(controls,Btn(T("Select","Выбрать"),()=>
            {
                prefs.Profiles.Remove(p); prefs.Profiles.Insert(0,p);
                ClearVpn();
            },Soft,Lavender));
            Add(controls,Space(Btn(T("Forget","Забыть"),()=>
            {
                if (!Confirm(T($"Forget {p.Id} in UniDNS? To erase the encrypted profile, remove it in WireGuard as well.",
                    $"Забыть {p.Id} в UniDNS? Для полного удаления удали профиль и в WireGuard."))) return;
                prefs.Profiles.Remove(p);
                ClearVpn();
            },Soft,Warn)));
            var left=Stack(Line(profileEditor,controls,12));
            Add(left,Label((selected?"●   ":"")+p.Label,15,selected?Mint:Text,true));
            Add(left,Label(p.Id,12,Muted));
        }
        if (!has)
            Add(Stack(profileEditor,10),Label(T("1. Install and open WireGuard for Windows.\n2. In your free Proton VPN account, open Downloads → WireGuard configuration. Create a Windows profile on a free server.\n3. Import the .conf here. Keep this file private.",
                "1. Установи и открой WireGuard для Windows.\n2. В бесплатном аккаунте Proton VPN открой Downloads → WireGuard configuration. Создай профиль Windows на бесплатном сервере.\n3. Импортируй .conf сюда. Никому не передавай этот файл."),14,Muted));
        var links=Add(profileEditor,new WrapPanel { Margin=new Thickness(0,13,0,0) });
        Add(links,Btn(WireGuardHost.Installed?T("Open WireGuard","Открыть WireGuard"):T("Get WireGuard","Скачать WireGuard"),
            ()=>Launch(WireGuardHost.Installed?WireGuardHost.App:"https://www.wireguard.com/install/"),Soft,Lavender));
        Add(links,Space(Btn("Proton VPN Free",()=>Launch("https://account.protonvpn.com/downloads"),Soft,Lavender)));
        Add(links,Space(Btn(T("Guide","Инструкция"),()=>Launch("https://protonvpn.com/support/wireguard-configurations"),Soft,Lavender)));

        var sites=PanelCard(main);
        vpnCheck=Btn(T("Check sites","Проверить"),CheckVpn,Soft,Mint);
        Add(Line(sites,vpnCheck),Label(T("Sites through VPN","Сайты через VPN"),18,Text,true));
        string[] labels=["ChatGPT","Claude","Gemini"];
        for (int i=0;i<3;i++)
        {
            int index=i;
            var open=Btn(T("Open ↗","Открыть ↗"),()=>
            {
                if (VpnRunning && vpn!.Active) Launch("https://"+Preferences.Sites[index]+"/");
                else Info(T("Connect VPN first.","Сначала подключи VPN."));
            },Soft,Lavender,13);
            var row=Line(sites,open,9);
            vpnLabels[i]=Label("",14,Muted);
            vpnLabels[i].Margin=new Thickness(4,0,15,0);
            DockPanel.SetDock(vpnLabels[i],Dock.Right);
            Add(row,vpnLabels[i]);
            Add(row,Label(labels[i],15,Text,true));
        }
        Add(Stack(sites,12),Label(T("HTTP status checks the public website only. Sign-in and regional availability can differ.",
            "HTTP-код относится к публичному сайту. Вход в аккаунт и доступность в регионе проверяй отдельно."),13,Muted));
    }

    void RefreshVpn()
    {
        bool dns=Running && vpn==null;
        string state=vpn?.State??"OFF";
        vpnState.Text=dns?T("DNS mode active","Режим DNS активен"):VpnStatus(state);
        vpnState.Foreground=state=="UP"?Mint:state is "OFF" or "WAIT" or "START" or "STOP"?Lavender:Warn;
        connect.Content=Running?T("Disconnect","Отключить"):T("Connect VPN","Подключить VPN");
        connect.IsEnabled=!busy && !closing && state!="STOP" && (Running || prefs.Profiles.Count>0 && WireGuardHost.Pending==null);
        profileEditor.IsEnabled=!busy && !Running;
        vpnInfo.Text=dns?T("Disconnect DNS mode before starting VPN.","Для запуска VPN отключи режим DNS."):state switch
        {
            "RETRY"=>T("Traffic may be blocked. Disconnect to go online directly or try another profile.","Трафик может быть заблокирован. Отключи VPN для прямого доступа или выбери другой профиль."),
            "UNVERIFIED"=>T("WireGuard replied. Cloudflare could not confirm the exit IP.","WireGuard ответил. Cloudflare не подтвердил внешний IP."),
            "BUSY"=>T("Disconnect existing WireGuard tunnels first.","Отключи другие туннели WireGuard."),
            "DELETED"=>T("Forget this profile and import it again.","Забудь профиль и импортируй заново."),
            "FAILED" or "LOST" or "PENDING"=>T("Check WireGuard and its log. Your traffic may go directly.","Проверь WireGuard и его журнал. Трафик может идти напрямую."),
            _=>T("All apps on this PC  ·  WireGuard  ·  Exit check via Cloudflare","Все приложения ПК  ·  WireGuard  ·  Проверка IP через Cloudflare")
        };
        ip.Text=vpn?.ExitIP??"—"; country.Text=vpn?.Region??"—"; latency.Text=vpn?.Latency??"—";
        vpnCheck.IsEnabled=!busy && VpnRunning && vpn!.Active;
        for (int i=0;i<3;i++) vpnLabels[i].Text=VpnRunning && vpn!.Active?vpnResults[i]:"—";
    }

    void ClearVpn()
    {
        vpn=null;
        Array.Fill(vpnResults,"—");
        Changed();
    }

    async Task<string> Admin(string request)
    {
        await using var guard=new GuardClient();
        await guard.Start(CancellationToken.None,true);
        return await guard.Request(request);
    }

    async void ImportVpn()
    {
        if (Running || busy || closing) return;
        if (!WireGuardHost.Installed) { Info(VpnStatus("MISSING")); return; }
        var pick=new Microsoft.Win32.OpenFileDialog { Filter="WireGuard (*.conf)|*.conf",Multiselect=false };
        if (pick.ShowDialog(this)!=true) return;
        busy=true;
        Refresh();
        try
        {
            string body;
            using (var stream=File.OpenRead(pick.FileName))
            {
                if (stream.Length>VpnConfig.Limit) throw new FormatException();
                using var reader=new StreamReader(stream);
                body=VpnConfig.Validate(await reader.ReadToEndAsync());
            }
            if (closing || !Confirm(T("Import this trusted profile into WireGuard's system store? The manager encrypts it. Your original file remains on disk. Administrator approval is required.",
                "Импортировать доверенный профиль в системное хранилище WireGuard? Менеджер зашифрует его. Исходный файл останется на диске. Нужны права администратора."))) return;
            string result=await Admin("IMPORT "+Convert.ToBase64String(Encoding.UTF8.GetBytes(body)));
            if (!VpnProfile.ValidId(result)) { Info(T("Open WireGuard, then retry import.","Открой WireGuard и повтори импорт.")); return; }
            prefs.Profiles.Insert(0,new(result,VpnProfile.Caption(Path.GetFileNameWithoutExtension(pick.FileName))));
            ClearVpn();
        }
        catch (FormatException) { Info(T("Use a full-tunnel WireGuard profile with one peer, IPv4, DNS and no scripts.",
            "Нужен профиль WireGuard с одним сервером, полным маршрутом IPv4 и DNS, без скриптов.")); }
        catch { if (!closing) Info(T("Import failed or cancelled. Check WireGuard.","Импорт отменён или не удался. Проверь WireGuard.")); }
        finally { busy=false; Refresh(); }
    }

    async void RecoverVpn()
    {
        if (Running || busy || !Confirm(T("Stop the previous UniDNS tunnel? Traffic will go directly.",
            "Остановить прошлый туннель UniDNS? Трафик пойдёт напрямую."))) return;
        busy=true;
        try { if (await Admin("RECOVER")!="OK") throw new IOException(); vpn=null; }
        catch { Info(T("Deactivate the UniDNS tunnel in WireGuard.","Отключи туннель UniDNS в WireGuard.")); }
        finally { busy=false; Render(); }
    }

    async void ToggleVpn()
    {
        if (closing || busy) return;
        if (Running) { await Stop(); return; }
        if (!WireGuardHost.Installed) { Info(VpnStatus("MISSING")); return; }
        if (prefs.Profiles.Count==0 || WireGuardHost.Pending!=null) return;
        var profile=prefs.Profiles[0];
        if (!Confirm(T($"Route this PC through {profile.Label} ({profile.Id})? The provider handles your traffic and DNS. Cloudflare checks the exit IP periodically. The network may be blocked during reconnection. Closing hides the window. Disconnect or Exit restores direct access.",
            $"Направить трафик ПК через {profile.Label} ({profile.Id})? Провайдер VPN будет обрабатывать трафик и DNS. Cloudflare периодически проверяет внешний IP. При переподключении сеть может быть недоступна. Закрытие свернёт окно в трей. Отключение или выход вернёт прямой доступ."))) return;
        cancel?.Dispose();
        cancel=new();
        var token=cancel.Token;
        session=null;
        Array.Fill(vpnResults,"—");
        var current=vpn=new VpnSession(profile.Id,journal);
        work=Task.Run(()=>current.Run(token));
        Refresh();
        await work;
        if (!closing && current==vpn) Render();
    }

    async void CheckVpn()
    {
        if (busy || !VpnRunning || vpn==null || !vpn.Active) return;
        busy=true;
        Array.Fill(vpnResults,"…");
        Refresh();
        try
        {
            var current=vpn;
            var token=cancel!.Token;
            var result=await Task.WhenAll(Preferences.Sites.Select(s=>current.CheckSite(s,token)));
            if (vpn==current) result.CopyTo(vpnResults,0);
        }
        finally { busy=false; Refresh(); }
    }
}
