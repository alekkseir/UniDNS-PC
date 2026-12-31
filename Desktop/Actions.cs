using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace UniDNS;

internal sealed partial class MainWindow
{
    bool Confirm(string message) => MessageBox.Show(this,message,"UniDNS",MessageBoxButton.YesNo,
        MessageBoxImage.Question,MessageBoxResult.No) == MessageBoxResult.Yes;
    void Info(string message) => MessageBox.Show(this,message,"UniDNS",MessageBoxButton.OK,MessageBoxImage.Information);
    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file+".tmp",JsonSerializer.Serialize(prefs.Copy()));
            File.Move(file+".tmp",file,true);
        }
        catch { Info(T("Settings could not be saved.","Не удалось сохранить настройки.")); }
    }

    async void Toggle()
    {
        if (closing) return;
        if (Running) { await Stop(); return; }
        if (busy) return;
        if (prefs.Hosts.Count==0) { page=1; Render(); return; }
        if (!Confirm(T("Use this queue for all Windows DNS queries on the main adapter? Providers see domain names and may proxy connections. Windows DNS returns during outages and on disconnect. Closing the window keeps UniDNS in the tray.",
            "Передавать все DNS-запросы Windows на основном адаптере через эту очередь? Серверы видят домены и могут перенаправлять соединения. При сбое или отключении вернётся DNS Windows. Закрытие окна свернёт UniDNS в трей.")
            +(prefs.AutoQuality?T("\nAuto-selection will check the three AI sites through these providers on connect and periodically through the active server.",
                "\nАвтоподбор проверит три ИИ-сайта через эти серверы при подключении и будет периодически проверять их через активный DNS."):"")
            +"\n\n"+string.Join("  →  ",prefs.Hosts))) return;
        Save();
        cancel?.Dispose();
        cancel = new();
        var token = cancel.Token;
        session = new(journal);
        var current = session;
        preview=[];
        work = Task.Run(() => current.Run(prefs.Copy(),token));
        Refresh();
        await work;
        if (current == session && !closing)
        {
            Render();
            if (current.State is Phase.Restore or Phase.Failure or Phase.Conflict) ShowWindow();
        }
    }

    async void Restore()
    {
        if (busy) return;
        if (!Confirm(T("Stop UniDNS and recover saved adapter DNS settings? Administrator approval is required.",
            "Остановить UniDNS и вернуть сохранённые настройки DNS? Нужны права администратора."))) return;
        busy = true;
        await Stop();
        bool ok;
        try { ok = await GuardClient.Restore(); } catch { ok=false; }
        session = null;
        busy = false;
        Render();
        Info(ok ? T("Recovery complete. No pending DNS changes.","Восстановление завершено. Незавершённых изменений нет.") :
            T("Could not verify recovery. Check DNS in Windows network settings.","Не удалось проверить восстановление. Проверь DNS в настройках сети Windows."));
    }

    async void CheckSites()
    {
        if (busy || prefs.Hosts.Count==0 || closing) return;
        if (Running)
        {
            if (session?.State==Phase.Active) session.CheckNow();
            Refresh();
            return;
        }
        busy=testing=true;
        Refresh();
        try
        {
            using var e=new Engine(prefs,Link.Current()?.Wifi==true,journal);
            await e.Review(true,CancellationToken.None);
            preview=e.LastComparison;
        }
        catch { if (!closing) Info(T("Comparison failed.","Не удалось сравнить DNS.")); }
        finally { busy=testing=false; Refresh(); }
    }

    void Changed()
    {
        prefs=prefs.Copy();
        Save();
        preview=[];
        Render();
    }

    void Servers(Panel main)
    {
        if (Running)
        {
            var stop = Btn(T("Disconnect","Отключить"),async () => await Stop(),Soft,Mint);
            Add(Line(main,stop),Label(T("Disconnect to edit settings.","Для изменения настроек отключи UniDNS."),14,Warn));
        }
        var content = editor = Stack(main);
        content.IsEnabled = !Running && !busy;
        var smart = PanelCard(content,Running?12:0);
        Add(smart,Label(T("Smart DNS queue","Очередь Smart DNS") + $"   {prefs.Hosts.Count}/8",18,Text,true));
        Add(Stack(smart,9),Label(T("The first available server starts the session. Site checks can switch it. Keep only providers you trust.",
            "При старте используется первый доступный сервер. Проверки сайтов могут его сменить. Оставь только те серверы, которым доверяешь."),14,Muted));
        foreach (var host in prefs.Hosts)
        {
            var actions = new StackPanel { Orientation=Orientation.Horizontal };
            int index = prefs.Hosts.IndexOf(host);
            if (index>0) Add(actions,Space(Btn("↑",() => { prefs.Hosts.Remove(host); prefs.Hosts.Insert(index-1,host); Changed(); })));
            if (index+1<prefs.Hosts.Count) Add(actions,Space(Btn("↓",() => { prefs.Hosts.RemoveAt(index); prefs.Hosts.Insert(index+1,host); Changed(); })));
            Add(actions,Space(Btn(T("Test","Тест"),() => Test(host,false),Soft,Mint)));
            Add(actions,Space(Btn(T("Remove","Удалить"),() =>
            {
                if (Confirm(T($"Remove {host} from the queue? You can add it again.",$"Удалить {host} из очереди? Сервер можно добавить снова.")))
                { prefs.Hosts.Remove(host); Changed(); }
            },Soft,Warn)));
            Add(Line(smart,actions,10),Label($"{index+1}.   {host}",14,index==0 ? Mint:Text,true));
        }
        if (prefs.Hosts.Count < 8)
        {
            Add(Stack(smart,18),Label(T("Custom DNS over TLS hostname","Свой сервер DNS over TLS"),14,Text,true));
            var field = new TextBox { FontSize=15, Foreground=Text, Background=Night, CaretBrush=Mint, Padding=new Thickness(10,8,10,8),
                MaxLength=270, BorderBrush=Soft, Margin=new Thickness(0,0,10,0) };
            Add(Line(smart,Btn(T("Test & add","Проверить и добавить"),() => Test(field.Text,true),Mint,Ink),9),field);
            Add(Stack(smart,14),Label(T("Select a shortcut to fill the field","Нажми на адрес, чтобы заполнить поле"),13,Muted));
            var shortcuts = Add(smart,new WrapPanel());
            foreach (var h in Preferences.Presets.Except(prefs.Hosts))
            {
                var pick=Btn(h,()=> { field.Text=h; field.Focus(); },Soft,Lavender,13);
                pick.Margin = new Thickness(0,7,7,0); Add(shortcuts,pick);
            }
        }
        Add(Stack(smart,18),Label(T("If the queue fails, UniDNS restores your previous Windows DNS settings and checks again automatically.",
            "Если вся очередь недоступна, UniDNS вернёт прежние настройки DNS Windows и продолжит проверку."),13,Muted));
    }

    async void Test(string input, bool add)
    {
        if (busy || Running) return;
        string host;
        try { host=Preferences.Normalize(input); }
        catch { Info(T("Enter a hostname such as dns.example.org.","Введи имя сервера, например dns.example.org.")); return; }
        if (add && prefs.Hosts.Contains(host)) { Info(T("Already in the queue.","Уже в очереди.")); return; }
        busy=true;
        bool ok=false;
        if (editor!=null) editor.IsEnabled=false;
        Cursor=System.Windows.Input.Cursors.Wait;
        try
        {
            using var engine=new Engine(prefs,false,journal);
            ok=await engine.TestHost(host,CancellationToken.None);
        }
        catch { }
        finally { busy=false; Cursor=null; if (editor!=null) editor.IsEnabled=true; }
        if (ok && add && prefs.Hosts.Count<8) { prefs.Hosts.Add(host); Changed(); }
        Info(host + Environment.NewLine + (ok ? (add ? T("DNS verified and added.","DNS проверен и добавлен.") : T("DNS responded over TLS.","Получен ответ DNS по TLS.")) :
            T("No valid DNS reply over TLS on port 853. Check the hostname and network.","Нет корректного ответа DNS по TLS на порту 853. Проверь имя и сеть.")));
    }

    void Diagnostics(Panel main)
    {
        previousRecording=journal.Recording;
        var summary=PanelCard(main,0);
        Add(summary,Label(T("Session statistics","Статистика сеанса"),18,Text,true));
        stats=Add(Stack(summary,10),Label("",14,Muted));
        var logs=PanelCard(main);
        Add(logs,Label(T("Diagnostic log","Журнал диагностики"),18,Text,true));
        Add(Stack(logs,8),Label(T("In memory for this session. Recording stops after 10 minutes. Export before exiting. Review the file before sharing.",
            "Хранится в памяти до выхода. Запись остановится через 10 минут. Сохрани файл до выхода и проверь его перед отправкой."),13,Muted));
        var include=Add(Stack(logs,12),new CheckBox { Content=T("Include queried domain names","Записывать имена запрашиваемых доменов"),
            IsChecked=names,Foreground=Warn,IsEnabled=!journal.Recording });
        include.Click += (_,_) => names=include.IsChecked==true;
        var buttons=Add(logs,new WrapPanel { Margin=new Thickness(0,14,0,0) });
        Add(buttons,Btn(journal.Recording ? T("Stop","Стоп") : T("Record","Запись"),() =>
        {
            if (journal.Recording) { journal.Stop(); names=false; }
            else journal.Start(names);
            Render();
        },Mint,Ink));
        Add(buttons,Space(Btn(T("Mark issue","Отметить сбой"),()=>journal.Log("MARK problem")))).IsEnabled=journal.Recording;
        Add(buttons,Space(Btn(T("Save TXT","Сохранить TXT"),Export)));
        Add(buttons,Space(Btn(T("Clear","Очистить"),()=>
        {
            if (Confirm(T("Clear the current recording?","Очистить текущий журнал?"))) { journal.Clear(); names=false; Render(); }
        },Soft,Warn)));
        recording=Add(Stack(logs,12),Label("",13,Mint));
        logPreview=Add(Stack(logs,10),Label("",12,Muted));
        logPreview.FontFamily=new FontFamily("Consolas");
    }

    void UpdateLogs(Stats? s)
    {
        stats.Text=s==null ? T("Connect to start collecting statistics.","Подключись, чтобы увидеть статистику.") :
            T($"DNS replies   {s.Requests-s.Errors}/{s.Requests}     Errors   {s.Errors}     Average   {s.Ms} ms\nCache hits   {s.Hits}     Merged   {s.Merged}     Switches   {s.Switches}",
              $"Ответы DNS   {s.Requests-s.Errors}/{s.Requests}     Ошибки   {s.Errors}     В среднем   {s.Ms} мс\nИз кеша   {s.Hits}     Объединено   {s.Merged}     Смены   {s.Switches}") +
            "\n\n"+string.Join("\n",s.Ratings);
        recording.Text=journal.Recording ? T("● Recording","● Идёт запись") : T("Recording is off","Запись выключена");
        if (s!=null && Running && session!.Started > 0)
        {
            var elapsed=TimeSpan.FromMilliseconds(Environment.TickCount64-session.Started);
            stats.Text= T("Connected session","Сеанс") + $"   {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}   ·   {session.Network}\n" + stats.Text;
        }
        logPreview.Text=journal.Snapshot(9);
    }
    void Export()
    {
        var data=journal.Snapshot();
        if (data.Length==0) { Info(T("The log is empty.","Журнал пуст.")); return; }
        var dialog=new Microsoft.Win32.SaveFileDialog { Filter="Text (*.txt)|*.txt",FileName=$"UniDNS-PC-{DateTime.Now:yyyyMMdd-HHmmss}.txt" };
        if (dialog.ShowDialog(this)!=true) return;
        try { File.WriteAllText(dialog.FileName,data); }
        catch { Info(T("Unable to write the log.","Не удалось записать журнал.")); }
    }

    internal void SmokeTest()
    {
        var original=prefs;
        foreach (bool ru in new[]{false,true})
        {
            prefs=new Preferences { Russian=ru };
            for (page=0;page<3;page++) { Render(); UpdateLayout(); }
            preview=prefs.Hosts.Select(h=>new ProviderScore(h,Preferences.Sites.Select(site=>new SiteSample(h,site,200,150,355,site=="claude.ai"?"region":null)).ToArray())).ToArray();
            page=0; Render(); UpdateLayout();
            preview=[];
            prefs.Hosts.Clear();
            page=0; Render(); UpdateLayout();
            page=1; Render(); UpdateLayout();
        }
        prefs=original;
        ExitApp();
    }
}
