using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UniDNS;

internal sealed partial class MainWindow
{
    static readonly string[] ServiceNames=["ChatGPT","Claude","Gemini"];
    (int Site,string? Server)? detail;
    bool shownEnabled;
    DateTimeOffset? expires;

    string ChangeTitle(SwitchRecord change) => change.Reason switch
    {
        SwitchReason.Manual => T("Manual selection","Ручной выбор"),
        SwitchReason.Comparison => T("Better site responses","Лучше отклик сайтов"),
        _ => T("DNS failed its check","Сбой проверки DNS")
    };

    Button FlatButton(FrameworkElement child,Action click,string name)
    {
        var frame=new FrameworkElementFactory(typeof(ContentPresenter));
        frame.SetValue(ContentPresenter.ContentProperty,new TemplateBindingExtension(ContentControl.ContentProperty));
        var button=new Button { Content=child, Cursor=Cursors.Hand,
            Template=new ControlTemplate(typeof(Button)) { VisualTree=frame } };
        System.Windows.Automation.AutomationProperties.SetName(button,name);
        button.Click+=(_,_)=>click();
        button.MouseEnter+=(_,_)=>button.Opacity=.76;
        button.MouseLeave+=(_,_)=>button.Opacity=1;
        return button;
    }

    FrameworkElement Logo(int index)
    {
        var canvas=new Canvas { Width=34, Height=34, VerticalAlignment=VerticalAlignment.Center };
        if (index==2)
        {
            var star=new System.Windows.Shapes.Path {
                Data=Geometry.Parse("M17 0 Q19 15 34 17 Q19 19 17 34 Q15 19 0 17 Q15 15 17 0 Z"),
                Fill=new LinearGradientBrush(Paint("#459EFF").Color,Paint("#C579F4").Color,60) };
            Add(canvas,star);
        }
        else if (index==1)
        {
            var orange=Paint(prefs.Light?"#B74C26":"#FF9367");
            for (int i=0;i<12;i++)
                Add(canvas,new Line { X1=17,Y1=2+(i%3),X2=17,Y2=18,Stroke=orange,StrokeThickness=3.6,
                    StrokeStartLineCap=PenLineCap.Round, RenderTransform=new RotateTransform(i*30,17,17) });
        }
        else
        {
            for (int i=0;i<6;i++)
            {
                var petal=Add(canvas,new Ellipse { Width=16, Height=18, Stroke=Mint, StrokeThickness=2,
                    RenderTransform=new RotateTransform(i*60,8,15) });
                Canvas.SetLeft(petal,9);
                Canvas.SetTop(petal,2);
            }
        }
        return canvas;
    }

    string StatusName(SiteSample? site) => site switch
    {
        null => T("Not checked","Нет проверки"),
        { Good:true, Slow:true } => T("Slow response","Медленный ответ"),
        { Good:true } => T("Site responded","Сайт ответил"),
        { Error:"region" } => T("Region restriction","Ограничение региона"),
        { Error:"blocked" } or { Code:403 } => T("Access denied","Отказ в доступе"),
        { Error:"redirect" } => T("Redirect","Переадресация"),
        { Error:"timeout" } => T("Timed out","Тайм-аут"),
        { Error:"dns" } => T("DNS error","Ошибка DNS"),
        { Error:"https" } => T("HTTPS error","Ошибка HTTPS"),
        { Error:"empty" } => T("Empty response","Пустой ответ"),
        { Error:"unknown" } => T("Inconclusive","Нет данных"),
        _ => $"HTTP {site.Code}"
    };

    string Explain(SiteSample sample) => sample switch
    {
        { Good:true, Slow:true } => T("The page took at least 2.5 seconds to respond. Try another DNS or repeat the check.",
            "Ответ занял не менее 2,5 секунды. Попробуй другой DNS или повтори проверку."),
        { Good:true } => T("No restriction was detected on the public page. Sign-in and messaging were not tested.",
            "На открытой странице нет известных признаков блокировки. Вход и отправку сообщений не проверяли."),
        { Error:"region" } => T("The page or redirect indicates a country restriction. Changing DNS may not change service availability.",
            "Сайт или адрес перехода указывает на ограничение по стране. Смена DNS может не помочь."),
        { Error:"blocked" } or { Code:403 } => T("The site refused this request or requires a browser check. Open it in your browser to confirm.",
            "Сайт отклонил запрос или требует проверки в браузере. Попробуй открыть его вручную."),
        { Error:"dns" } => T("The resolver returned no usable public address. Check the network and test the server.",
            "Сервер не вернул подходящий публичный адрес. Проверь сеть и запусти тест DNS."),
        { Error:"https" } => T("An address was found but the HTTPS request failed. Check the network and system clock.",
            "Адрес получен, но запрос HTTPS не прошёл. Проверь сеть и системное время."),
        { Error:"timeout" } => T("DNS and HTTPS did not finish within four seconds. Check the network and retry.",
            "Проверка DNS и HTTPS не завершилась за четыре секунды. Проверь сеть и повтори попытку."),
        { Error:"redirect" } => T("The site redirected the request. Open the site in a browser to see the destination.",
            "Сайт перенаправил запрос. Открой сайт в браузере, чтобы увидеть результат."),
        _ => T("The reply did not confirm a usable page. Retry or open the site in a browser.",
            "По ответу нельзя подтвердить загрузку страницы. Повтори проверку или открой сайт в браузере.")
    };

    ProviderScore? ScoreFor(ProviderScore[] scores,string current,int index,string? serverName=null)
    {
        string host=serverName ?? (index==2 && prefs.GeminiHost!=""?prefs.GeminiHost:current);
        return host=="" ? scores.FirstOrDefault() : scores.FirstOrDefault(x=>x.Server==host);
    }

    void ServiceLine(ProviderScore[] scores,string current,int index)
    {
        var score=ScoreFor(scores,current,index);
        var item=score?.Sites[index];
        bool good=item is { Good:true,Slow:false };
        var color=item==null?Muted:good?Mint:Warn;
        var grid=new Grid { Background=Brushes.Transparent, MinHeight=60 };
        foreach (var width in new[]{46,0,0,95,24})
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width=width==0?new GridLength(1,GridUnitType.Star):new GridLength(width) });
        Add(grid,Logo(index));
        Grid.SetColumn(Add(grid,Label(ServiceNames[index],17,Text,true)),1);
        var title=(item==null?"":good?"✓  ":"!  ")+StatusName(item);
        Grid.SetColumn(Add(grid,Label(title,15,color,true)),2);
        var latency=item==null?"—":item.Total+T(" ms"," мс");
        var duration=Add(grid,Label(latency,15,Muted));
        duration.HorizontalAlignment=HorizontalAlignment.Right;
        Grid.SetColumn(duration,3);
        if (item!=null)
        {
            var chevron=Add(grid,Label("›",24,Muted));
            chevron.HorizontalAlignment=HorizontalAlignment.Right;
            Grid.SetColumn(chevron,4);
        }
        var border=Box(grid,Brushes.Transparent,0,0);
        border.BorderBrush=Soft;
        border.BorderThickness=new Thickness(0,0,0,1);
        if (item==null) Add(results,border);
        else Add(results,FlatButton(border,()=>OpenDetail(index),ServiceNames[index]+" "+title+" "+latency));
    }

    void OpenDetail(int site,string? host=null)
    {
        detail=(site,host);
        shown=null;
        Refresh();
    }

    bool ShowDetail(ProviderScore[] scores,string current,int index,string? host,bool canChoose)
    {
        var row=ScoreFor(scores,current,index,host);
        if (row==null) return false;
        var item=row.Sites[index];
        var header=Line(results,Btn(T("‹   Back","‹   Назад"),()=>{ detail=null; shown=null; Refresh(); },Soft,Text));
        var brand=Stack(header,0,true);
        Add(brand,Logo(index));
        Add(brand,Label(ServiceNames[index],21,Text,true)).Margin=new Thickness(12,0,0,0);
        var color=item.Good && !item.Slow?Mint:Warn;
        Add(Stack(results,10),Label(StatusName(item),18,color,true));
        Add(Stack(results,5),Label(Explain(item),15));
        string unit=T(" ms"," мс");
        Add(Stack(results,10),Label($"{row.Server}   ·   {item.Total}{unit}   ·   {row.Updated.LocalDateTime:T}",14,Muted,true));
        string timings=$"{item.Host}    DNS {item.DnsMs}{unit}";
        if (item.WebMs!=0 || item.Code!=0) timings+=$"    HTTPS {item.WebMs}{unit}";
        if (item.Code!=0) timings+=$"    HTTP {item.Code}";
        Add(Stack(results,9),new Expander { Header=Label(T("Technical details","Технические подробности"),14,Lavender,true),
            Foreground=Text,Content=Box(Label(timings,14,Muted),Night,10,8) });
        if (index==2 && prefs.GeminiHost!="")
            Add(Stack(results,9),Label(T("Gemini is pinned. Change its DNS in Settings.","DNS для Gemini закреплён. Изменить его можно в настройках."),14,Muted));
        else if (canChoose && current==row.Server && (!item.Good || item.Slow))
        {
            var other=ProviderScore.Alternative(scores,item,prefs.GeminiHost,DateTimeOffset.Now,prefs.ReviewSpeed);
            if (other!=null)
            {
                expires=other.Updated.AddMinutes(ReviewSchedule.Minutes(prefs.ReviewSpeed).All);
                var alt=new StackPanel();
                Add(Stack(results,12),Box(alt,ActivePower,14,12));
                var use=Btn(T("Switch DNS","Сменить DNS"),()=>
                {
                    if (session?.Comparison!=scores || session.Stats?.Smart!=current || DateTimeOffset.Now>expires)
                    { shown=null; Refresh(); return; }
                    session.Choose(other.Server);
                    detail=null;
                    shown=null;
                    Refresh();
                },Mint,Ink);
                Add(Line(alt,use),Label($"{other.Server}   ·   {other.Sites[index].Total}{unit}   ·   {other.Updated.LocalDateTime:T}",16,Mint,true));
                Add(Stack(alt,5),Label(prefs.AiOnly && prefs.Hosts.Count>0?
                    T("Changes the shared DNS for AI sites.","Изменится общий DNS для ИИ."):
                    T("Changes the shared DNS for all sites.","Изменится общий DNS для всех сайтов."),14,Text));
            }
            else Add(Stack(results,9),Label(T("No recent better result. Refresh the comparison.",
                "Свежих результатов лучше текущего нет. Обнови сравнение."),14,Muted));
        }
        var retry=Add(Stack(results,12),Btn(T("Check again","Проверить ещё раз"),CheckSites,Soft,Lavender));
        retry.HorizontalAlignment=HorizontalAlignment.Left;
        retry.IsEnabled=check.IsEnabled;
        return true;
    }
}
