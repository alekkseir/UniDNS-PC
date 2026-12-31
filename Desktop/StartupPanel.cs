using System.Windows;
using System.Windows.Controls;

namespace UniDNS;

internal sealed partial class MainWindow
{
    readonly StartupRegistration startup=StartupRegistration.Current;
    bool settingsLoaded;

    internal async void StartInTray(LoginMode mode)
    {
        // A command line by itself never grants permission to connect.
        if (mode!=LoginMode.Connect || startup.Read()!=LoginMode.Connect) return;
        if (!settingsLoaded || (prefs.Hosts.Count==0 && !prefs.AiOnly) || RecoveryPending())
        {
            ShowWindow();
            if (!settingsLoaded || (prefs.Hosts.Count==0 && !prefs.AiOnly))
                Info(T("Automatic connection skipped. Review your DNS settings.",
                    "Автоподключение пропущено. Проверь настройки DNS."));
            return;
        }
        await Connect(true);
    }

    static bool RecoveryPending()
    {
        try { return new WindowsDns().Load().Count>0; }
        catch { return true; }
    }

    void StartupPanel(Panel main)
    {
        var card=PanelCard(main);
        var row=Add(card,new WrapPanel());
        var mode=startup.Read();
        bool enabled=mode is LoginMode.Tray or LoginMode.Connect;
        var launch=Add(row,new CheckBox {
            Content=T("Start with Windows","Запускать вместе с Windows"),
            Foreground=Text,IsChecked=enabled,IsEnabled=mode!=LoginMode.Unavailable,
            Margin=new Thickness(0,0,24,6),FontSize=14
        });
        var connect=Add(row,new CheckBox {
            Content=T("Connect on sign-in","Подключаться при входе"),
            Foreground=Text,IsChecked=mode==LoginMode.Connect,
            IsEnabled=enabled && (mode==LoginMode.Connect || prefs.Hosts.Count>0 || prefs.AiOnly),
            Margin=new Thickness(0,0,0,6),FontSize=14
        });
        string help=mode switch
        {
            LoginMode.Unavailable => T("Cannot read Windows startup settings.","Не удалось прочитать параметры автозагрузки Windows."),
            LoginMode.Other => T("A different startup entry exists. Enable to update the path.",
                "В автозагрузке указан другой путь. Включи запуск, чтобы обновить его."),
            LoginMode.Connect => T("Windows may ask for administrator approval each time you sign in.",
                "При каждом входе Windows может запросить права администратора."),
            _ => T("Start in the system tray. Keep the EXE in its current folder.",
                "При входе UniDNS свернётся в трей. Оставь EXE в этой папке.")
        };
        Add(card,Label(help,13,Muted));
        launch.Click+=(_,_)=>ChangeStartup(mode,enabled ? LoginMode.Off : LoginMode.Tray);
        connect.Click+=(_,_)=>ChangeStartup(mode,mode==LoginMode.Connect ? LoginMode.Tray : LoginMode.Connect);
    }

    void ChangeStartup(LoginMode previous, LoginMode next)
    {
        try
        {
            if (busy || closing) return;
            if (previous==LoginMode.Other && !Confirm(T(
                "Replace the existing UniDNS-PC startup entry with this copy?",
                "Заменить существующую запись автозагрузки UniDNS-PC на эту копию?"))) return;
            if (next==LoginMode.Connect)
            {
                if (!Confirm(T("Connect on each Windows sign-in using the latest saved settings? Windows may request administrator approval.",
                    "Подключаться при каждом входе в Windows с последними сохранёнными настройками? Windows может запросить права администратора.")
                    +"\n\n"+ConnectionNotice()) || !Save()) return;
            }
            startup.Set(previous,next);
        }
        catch (PathTooLongException)
        {
            Info(T("Move the EXE to a shorter path and try again.","Перемести EXE в папку с более коротким путём и повтори попытку."));
        }
        catch (Exception)
        {
            Info(T("Could not change Windows startup. Check your account permissions.",
                "Не удалось изменить автозагрузку Windows. Проверь права учётной записи."));
        }
        finally { Render(); }
    }
}
