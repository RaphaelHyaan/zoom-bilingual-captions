using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text;
using System.Collections.Generic;

partial class CaptionWindow {
    readonly string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ZoomCaption");
    string python {
        get {
            string cfg=Path.Combine(folder,"python.path");
            if(File.Exists(cfg))return File.ReadAllText(cfg).Trim();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"anaconda3","python.exe");
        }
    }
    Window win;
    Button start,source,demo;
    TextBlock status,en,zh;
    Border[] meter;
    Process worker;
    CaptionHistory archive;
    string selected="zoom", mode="", state="";
    bool closed, error, seen;
    DateTime sound;
    string idleText;
    T Get<T>(string s) where T:FrameworkElement {return (T)win.FindName(s);}
    Brush Paint(string c) {return (Brush)new BrushConverter().ConvertFromString(c);}
    void Message(string a,string b) {en.Text=a;zh.Text=b;}

    const string Play="M1,1 Q1,0 2,0.5 L12,6 Q13,6.5 12,7 L2,12.5 Q1,13 1,12 Z";
    const string Square="M3,1 H10 Q12,1 12,3 V10 Q12,12 10,12 H3 Q1,12 1,10 V3 Q1,1 3,1 Z";
    int theme=0;

    bool compact,enhance=true,speech=true,context=true,asrFallback=false;
    bool LiveSpeech {get {return enhance && speech;}}
    string SpeechLabel {get {return !enhance?"完全离线":asrFallback?"已回退本机识别":speech?"OpenAI 识别":"本机识别";}}
    string model="gpt-6.3-astra",errCloud="";
    Geometry camera;
    bool UsesMic {get {return selected=="mic" || selected=="mix";}}
    class Line {
        public string Id;
        public StackPanel Body;
        public TextBlock En,Zh;
        public bool Done,Final;
    }
    List<Line> history=new List<Line>();
    ScrollViewer feed;
    StackPanel lines;
    bool follow=true;
    int keep=4;
    void Follow(bool enable){
        follow=enable;
        Get<Button>("Follow").Visibility=follow?Visibility.Collapsed:Visibility.Visible;
        if(follow)feed.ScrollToEnd();
    }
    void ResetLines(){
        seen=false;
        history.Clear();
        lines.Children.Clear();
        feed.Visibility=Visibility.Collapsed;
        Get<StackPanel>("Welcome").Visibility=Visibility.Visible;
        Follow(true);
    }
    void Reflow(){
        while(history.Count>keep){ lines.Children.RemoveAt(0);history.RemoveAt(0); }
        for(int i=0;i<history.Count;i++){
            var item=history[i];
            bool active=i==history.Count-1;
            item.En.FontSize=Math.Max(14,en.FontSize-(active?0:2));
            item.Zh.FontSize=Math.Max(16,zh.FontSize-(active?0:3));
            item.Body.Opacity=active?1:.84;
            item.Body.Margin=new Thickness(0,(i==0?0:(compact?9:14)),0,0);
        }
        if(follow)feed.ScrollToEnd();
    }
    Line AddLine(string id){
        var line=new Line{Id=id,Body=new StackPanel()};
        line.En=new TextBlock{FontFamily=en.FontFamily,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.None};
        line.En.SetResourceReference(TextBlock.ForegroundProperty,"Sub");
        line.Zh=new TextBlock{FontFamily=zh.FontFamily,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.None,Margin=new Thickness(0,3,0,0)};
        line.Zh.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        line.Zh.Visibility=Visibility.Collapsed;
        line.Body.Children.Add(line.En);line.Body.Children.Add(line.Zh);
        lines.Children.Add(line.Body);
        history.Add(line);
        Get<StackPanel>("Welcome").Visibility=Visibility.Collapsed;
        feed.Visibility=Visibility.Visible;
        seen=true;
        Reflow();
        return line;
    }
    void UpdateRow(string[] a){
        if(a.Length<3)return;
        var line=history.Find(r=>r.Id==a[1]);
        bool input=a[0]=="DRAFT" || a[0]=="FINAL";
        if(input && line==null)line=AddLine(a[1]);
        if(line==null || line.Done)return;
        if(input){
            if(line.Final)return;
            line.En.Text=a[2]+(a[0]=="DRAFT"?" …":"");
            if(a[0]=="FINAL"){
                line.Final=true;
                if(enhance)OnlineStatus("busy");
                line.Zh.Text="翻译中…";line.Zh.Opacity=.54;
                line.Zh.Visibility=Visibility.Visible;
            }
        } else {
            line.Zh.Opacity=1;line.Zh.Text=a[2];
            line.Zh.Visibility=Visibility.Visible;
            if(a[0]=="DONEZH"){
                line.Done=true;
                bool fallback=enhance && a.Length>3 && a[3]!="gpt";
                errCloud=fallback?" 连接失败或服务受限，已使用本机翻译。":"";
                if(fallback)line.Zh.ToolTip="本句为离线翻译";
                OnlineStatus(fallback?"error":history.Exists(r=>r.Final && !r.Done)?"busy":"ok");
            }
        }
        if(follow)feed.ScrollToEnd();
    }
    void OnlineStatus(string state){
        var b=Get<Button>("Cloud");
        string value=enhance?(model=="gpt-6.3-astra"?"GPT-6.3 Astra":"GPT-6.2 Sol"):"完全离线";
        string tip=enhance?((LiveSpeech && !asrFallback?"语音发送至 OpenAI。":"音频留在本机。")+(context?"GPT 翻译参考本次会话前两句英文。":"GPT 翻译仅接收本句英文。")):"本地识别与翻译，不连接 OpenAI。";
        if(state=="error" || errCloud!=""){value="本机翻译";tip+=errCloud;}
        if(asrFallback)tip+="实时识别连接失败，已切换为本机识别。重新开始字幕可重试。";
        Get<TextBlock>("CloudLabel").Text=value;
        b.ToolTip=tip;ToolTipService.SetShowOnDisabled(b,true);
        Get<System.Windows.Shapes.Path>("CloudSymbol").Data=Geometry.Parse(enhance?
            "M5,13.5 H13.7 A3.8,3.8 0 0 0 14,6 A5.4,5.4 0 0 0 3.5,6.8 A3.5,3.5 0 0 0 5,13.5 Z":
            "M3,2 H14 Q16,2 16,4 V10 Q16,12 14,12 H3 Q1,12 1,10 V4 Q1,2 3,2 Z M8.5,12 V15 M5,15 H11");
    }
    void CloudMode(){
        var list=OpenMenu(Get<Button>("Cloud"),"语音识别与翻译");
        Action save=()=>{popup.IsOpen=false;SetIdle();SavePrefs();};
        var live=Option("OpenAI 识别  +  GPT 翻译",()=>{enhance=true;speech=true;save();});
        var text=Option("本机识别  +  GPT 翻译",()=>{enhance=true;speech=false;save();});
        var local=Option("完全离线",()=>{enhance=false;speech=false;save();});
        live.ToolTip="开始后把所选语音发给 OpenAI 进行实时英文转写，再翻译成中文。";
        text.ToolTip="音频留在本机，仅将英文发给 GPT 翻译。";
        local.ToolTip="本机识别和翻译，不调用 API。";
        var active=enhance?(speech?live:text):local;
        active.SetResourceReference(Button.BackgroundProperty,"Hover");
        active.Content="✓   "+active.Content;
        list.Children.Add(live);list.Children.Add(text);list.Children.Add(local);
        if(enhance) {
            var head=new TextBlock{Text="中文翻译",FontSize=12.5,Margin=new Thickness(12,13,8,5)};
            head.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            list.Children.Add(head);
            var astra=Option("GPT-6.3 Astra   ·   质量优先",()=>{model="gpt-6.3-astra";save();});
            var sol=Option("GPT-6.2 Sol   ·   速度优先",()=>{model="gpt-6.2-sol";save();});
            var current=model=="gpt-6.3-astra"?astra:sol;
            current.SetResourceReference(Button.BackgroundProperty,"Hover");
            current.Content="✓   "+current.Content;
            list.Children.Add(astra);list.Children.Add(sol);
            var ctx=Option((context?"✓   ":"")+"翻译时参考前两句英文",()=>{context=!context;save();});
            ctx.ToolTip=context?"点击关闭。关闭后只发送当前英文给翻译模型。":"点击开启。仅参考当前会话，停止时清空。";
            list.Children.Add(ctx);
            var note=new TextBlock{Text=(speech?"语音和英文会发给 OpenAI。":"只向 OpenAI 发送英文文本。")+"按用量计费。",FontSize=12,Margin=new Thickness(12,8,9,6),LineHeight=19};
            note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            list.Children.Add(note);
        }
        popup.IsOpen=true;
    }
    Popup popup;
    string pref=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ZoomCaption","appearance.txt");
    void SavePrefs(){
        try{File.WriteAllText(pref,theme+" "+(int)en.FontSize+" "+(int)win.Width+" "+(win.Topmost?1:0)+" "+(enhance?1:0)+" "+(model=="gpt-6.3-astra"?63:62)+" "+keep+" "+(speech?1:0)+" "+(context?1:0));}catch{}
    }
    void ReadPrefs(){
        try {
            if(!File.Exists(pref))return;
            string[] parts=File.ReadAllText(pref).Trim().Split(' ');
            if(parts.Length<4 || parts.Length>9)return;
            int[] a=Array.ConvertAll(parts,int.Parse);
            if(a[0]>=0 && a[0]<=2)theme=a[0];
            ResizeText(a[1]-(int)en.FontSize);
            win.Width=Math.Max(win.MinWidth,Math.Min(SystemParameters.WorkArea.Width-10,a[2]));
            win.Topmost=a[3]!=0;
            if(a.Length>=5)enhance=a[4]!=0;
            if(a.Length>=6)model=a[5]==62?"gpt-6.2-sol":"gpt-6.3-astra";
            if(a.Length>=7 && a[6]==3)keep=3;
            if(a.Length>=8)speech=a[7]==1;
            if(a.Length>=9)context=a[8]==1;
        }catch{}
    }
    void ApplyTheme(){
        bool dark=theme==2;
        if(theme==0)try{
            dark=Convert.ToInt32(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))==0;
        }catch{}
        var r=Application.Current.Resources;
        r["Ink"]=Paint(dark?"#F4F4F4":"#191919");
        r["Paper"]=Paint(dark?"#232323":"#FFFFFF");
        r["Line"]=Paint(dark?"#434343":"#E3E3E3");
        r["Hover"]=Paint(dark?"#393939":"#F2F2F2");
        r["Muted"]=Paint(dark?"#B2B2B2":"#737373");
        r["Sub"]=Paint(dark?"#C4C4C4":"#606060");
        r["Live"]=Paint(dark?"#5CD796":"#149765");
    }
    void TogglePin(){
        win.Topmost=!win.Topmost;
        UpdatePin();
    }
    void UpdatePin(){
        Get<System.Windows.Shapes.Path>("PinMark").SetResourceReference(System.Windows.Shapes.Path.FillProperty,win.Topmost?"Ink":"Paper");
        Get<Button>("Pin").ToolTip=win.Topmost?"取消置顶":"保持置顶";
    }
    void ToggleCompact(){
        compact=!compact;
        Follow(true);Reflow();
        Get<DockPanel>("Header").Visibility=Get<DockPanel>("Footer").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        Get<StackPanel>("Mini").Visibility=compact?Visibility.Visible:Visibility.Collapsed;
        Get<Grid>("ContentArea").Margin=compact?new Thickness(20,14,12,15):new Thickness(22,20,22,23);
        Get<Border>("Card").CornerRadius=new CornerRadius(compact?17:21);
        if(popup!=null)popup.IsOpen=false;
    }
    void SetIdle() {
        ResetLines();errCloud="";asrFallback=false;OnlineStatus("");
        string msg=selected=="zoom"?"点击「开始字幕」，实时查看英中对照。":
            UsesMic?"应用静音后，字幕仍会接收麦克风声音。":"将翻译所选播放设备上所有应用的声音。";
        if(enhance && (!settings.Valid || !settings.HasKey))msg="请在右上角的设置中配置 API 密钥，或选择完全离线。";
        Message("English captions will appear here.",msg);
        Hint("");
    }
    void Hint(string text) {
        bool on=worker!=null && !error;
        bool live=on && (text.Contains("识别中") || text.Contains("试播"));
        var dot=Get<System.Windows.Shapes.Ellipse>("Dot");
        dot.SetResourceReference(System.Windows.Shapes.Ellipse.FillProperty, live?"Live":"Muted");
        dot.Opacity=live?1:.55;
        dot.Height=dot.Width=live?6:3;
        dot.Margin=live?new Thickness(13,0,7,0):new Thickness(11,0,10,0);
        if(text.Contains("识别中"))text="正在识别";
        if(text.Contains("等待声音"))text="等待声音";
        if(text.Contains("试播中"))text="试播中";
        status.Text=asrFallback?"已回退本机识别":text;
        dot.Visibility=status.Text==""?Visibility.Collapsed:Visibility.Visible;
        status.ToolTip=status.Text;
        var mini=Get<TextBlock>("MiniMic");
        mini.Text=(UsesMic && (worker==null || mode!="demo")?"麦克风 · ":"")+(LiveSpeech && !asrFallback?"OpenAI":enhance?"本机识别":"离线");
        mini.ToolTip=SpeechLabel+(UsesMic?"。麦克风独立于应用的静音按钮。":"");
    }
    void ResizeText(int offset) {
        en.FontSize=Math.Min(33,Math.Max(15,en.FontSize+offset));
        zh.FontSize=en.FontSize+4;
        if(history.Count>0)Reflow();
    }
    void Controls(bool on) {
        source.IsEnabled=!on;
        Get<Button>("Cloud").IsEnabled=!on;
        Get<Button>("Settings").IsEnabled=!on;
        Get<Button>("Settings").ToolTip=on?"停止字幕后可更改设置":"设置  Ctrl+,";
        ToolTipService.SetShowOnDisabled(Get<Button>("Settings"),true);
        Get<TextBlock>("MiniMic").Visibility=Visibility.Visible;
        demo.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        string action=on?(mode=="demo"?"停止试播":"停止字幕"):"开始字幕";
        Get<TextBlock>("Action").Text=action;
        Get<Button>("MiniStart").ToolTip=action;
        Get<System.Windows.Shapes.Path>("ActionIcon").Data=Get<System.Windows.Shapes.Path>("MiniIcon").Data=Geometry.Parse(on?Square:Play);
        foreach(var b in meter)b.Opacity=1;
    }
    void RunOrStop(){if(worker==null)Launch(selected);else Stop();}
    void Bind(string name, Action action) {Get<Button>(name).Click+=delegate {action();};}
    Button Option(string label,Action cb) {
        var b=new Button{Style=(Style)win.FindResource(typeof(Button)),Content=label,Padding=new Thickness(12,0,12,0),Height=34,MinWidth=38};
        b.SetResourceReference(Button.ForegroundProperty,"Ink");
        b.Click+=delegate {cb();};
        return b;
    }
    StackPanel OpenMenu(Button anchor,string heading) {
        if(popup!=null)popup.IsOpen=false;
        var list=new StackPanel {MinWidth=244, MaxWidth=405};
        var head=new TextBlock {Text=heading, Margin=new Thickness(12,6,8,7),FontSize=12.5};
        head.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        list.Children.Add(head);
        var panel=new Border {CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1),Padding=new Thickness(5),Margin=new Thickness(9),Child=new ScrollViewer{Content=list,MaxHeight=Math.Min(455,SystemParameters.WorkArea.Height-48),VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        panel.SetResourceReference(Border.BackgroundProperty,"Paper");panel.SetResourceReference(Border.BorderBrushProperty,"Line");
        panel.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=12,ShadowDepth=2,Opacity=.15};
        popup=new Popup {PlacementTarget=anchor,Placement=PlacementMode.Top,HorizontalOffset=-8,VerticalOffset=4,AllowsTransparency=true,StaysOpen=false,Child=panel};
        return list;
    }
    void ShowFormat(){
        var panel=OpenMenu(Get<Button>("Format"),"字幕字号");
        var row=new DockPanel {Margin=new Thickness(3,0,3,6)};
        var value=new TextBlock{FontSize=13,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        value.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        Action<int> change=n=>{ResizeText(n);value.Text="英 "+en.FontSize+"   /   中 "+zh.FontSize;};
        change(0);
        var down=Option("A−",()=>change(-2));
        var up=Option("A+",()=>change(2));
        DockPanel.SetDock(up,Dock.Right);
        row.Children.Add(down);row.Children.Add(up);row.Children.Add(value);
        panel.Children.Add(row);
        var line=new Border{Height=1,Margin=new Thickness(9,2,9,7)};
        line.SetResourceReference(Border.BackgroundProperty,"Line");
        panel.Children.Add(line);
        var count=Option("保留最近 "+keep+" 组字幕   ⇄",()=>{
            keep=keep==4?3:4;Reflow();popup.IsOpen=false;
            if(worker==null && !seen)SetIdle();
            SavePrefs();
        });
        count.ToolTip="切换显示 3 组或 4 组字幕";
        panel.Children.Add(count);
        string[] names={"跟随系统","浅色","深色"};
        for(int i=0;i<3;i++){
            int t=i;
            var b=Option(names[t],()=>{theme=t;ApplyTheme();popup.IsOpen=false;});
            if(t==theme) {b.SetResourceReference(Button.BackgroundProperty,"Hover");b.Content="✓   "+names[t];}
            panel.Children.Add(b);
        }
        popup.IsOpen=true;
    }
    Button Item(string label,string key) {
        var b=Option(label,()=>{
            selected=key;
            Get<TextBlock>("SourceLabel").Text=SourceName(key);
            Get<System.Windows.Shapes.Path>("InputSymbol").Data=UsesMic?Geometry.Parse("M5,4 A3,3 0 0 1 11,4 V8 A3,3 0 0 1 5,8 Z M2,8 A6,6 0 0 0 14,8 M8,14 V17 M5,17 H11"):camera;
            source.ToolTip=label;
            popup.IsOpen=false;
            SetIdle();
        });
        b.Content=new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=366};
        b.ToolTip=label;
        if(key==selected)b.SetResourceReference(Button.BackgroundProperty,"Hover");
        return b;
    }
    void ShowSources(){
        var panel=OpenMenu(source,"音频来源");
        var owner=popup;
        panel.Children.Add(Item(AppName=="Zoom"?"仅 Zoom 桌面版":"仅 "+AppName,"zoom"));
        panel.Children.Add(Item("仅麦克风（系统默认输入）","mic"));
        panel.Children.Add(Item(AppName+" + 麦克风（建议戴耳机）","mix"));
        panel.Children.Add(Item("系统默认设备（所有应用）","default"));
        var pending=Option("正在查找播放设备…",delegate {});
        pending.IsEnabled=false;
        panel.Children.Add(pending);owner.IsOpen=true;
        ThreadPool.QueueUserWorkItem(delegate {
            string result="";
            try {
                using(var p=NewProcess("devices")) {
                    p.Start();p.BeginErrorReadLine();
                    result=p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                }
            } catch{}
            Post(()=>{
                if(!owner.IsOpen)return;
                panel.Children.Remove(pending);
                foreach(string row in result.Split('\n')) {
                    string[] a=row.Trim().Split('\t');
                    int id;
                    if(a.Length==3 && a[0]=="DEVICE" && int.TryParse(a[1],out id))panel.Children.Add(Item(a[2]+"（所有应用）",id.ToString()));
                }
            });
        });
    }

    public Window Create() {
        ApplyTheme();
        using(var f=File.OpenRead(Path.Combine(folder,"window.xaml")))win=(Window)XamlReader.Load(f);
        start=Get<Button>("Start"); source=Get<Button>("Source"); demo=Get<Button>("Demo");
        status=Get<TextBlock>("Status"); en=Get<TextBlock>("English"); zh=Get<TextBlock>("Chinese");
        meter=new Border[]{Get<Border>("lev1"),Get<Border>("lev2"),Get<Border>("lev3"),Get<Border>("lev4")};
        camera=Get<System.Windows.Shapes.Path>("InputSymbol").Data;
        Rect bounds=SystemParameters.WorkArea;
        lines=Get<StackPanel>("Lines");feed=Get<ScrollViewer>("Feed");
        feed.MaxHeight=Math.Max(155,Math.Min(500,bounds.Height*.55));
        feed.ScrollChanged+=(s,e)=>{
            if(e.ExtentHeightChange!=0 || e.ViewportHeightChange!=0){
                if(follow)feed.ScrollToEnd();
            } else if(e.VerticalChange!=0){
                follow=feed.VerticalOffset>=feed.ScrollableHeight-2;
                Get<Button>("Follow").Visibility=follow?Visibility.Collapsed:Visibility.Visible;
            }
        };
        Bind("Follow",()=>Follow(true));
        Bind("History",OpenHistory);
        Bind("Settings",ShowSettings);
        win.Width=Math.Min(win.Width,bounds.Width-18);
        ReadPrefs();
        if(!settings.HasKey)enhance=false;
        Get<TextBlock>("SourceLabel").Text=SourceName(selected);
        source.ToolTip=SourceName(selected);
        ApplyTheme();UpdatePin();SetIdle();Controls(false);
        win.Left=bounds.Left+(bounds.Width-win.Width)/2;
        win.Top=Math.Max(bounds.Top,bounds.Bottom-298);
        win.SizeChanged+=(s,e)=>{
            if (e.HeightChanged && e.PreviousSize.Height>1 && win.WindowState==WindowState.Normal)
                win.Top=Math.Max(SystemParameters.VirtualScreenTop,win.Top+e.PreviousSize.Height-e.NewSize.Height);
        };
        win.MouseLeftButtonDown+=(s,e)=>{if(e.ButtonState==MouseButtonState.Pressed)win.DragMove();};
        Get<Thumb>("SizeGrip").DragDelta+=(s,e)=>{win.Width=Math.Min(SystemParameters.VirtualScreenWidth-10, Math.Max(win.MinWidth,win.Width+e.HorizontalChange));};
        Bind("Format",ShowFormat);Bind("Pin",TogglePin);
        Bind("Compact",ToggleCompact);Bind("Expand",ToggleCompact);
        Bind("MiniStart",RunOrStop);
        Bind("Minimize",()=>win.WindowState=WindowState.Minimized);
        Bind("Quit",()=>win.Close());
        Bind("Demo",()=>Launch("demo"));
        Bind("Source",ShowSources);Bind("Cloud",CloudMode);
        Bind("Start",RunOrStop);
        win.KeyDown+=(s,e)=>{
            if(e.Key==Key.End)Follow(true);
            if(e.Key==Key.Escape && worker!=null)Stop();
            if(e.Key==Key.M && Keyboard.Modifiers==ModifierKeys.Control)ToggleCompact();
            if(e.Key==Key.OemComma && Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;ShowSettings();}
            if(e.Key==Key.H && Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;OpenHistory();}
        };
        win.Closing+=delegate {
            closed=true;
            if(popup!=null)popup.IsOpen=false;
            SavePrefs();
            Stop();
        };
        var check=new DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        check.Tick+=delegate {
            if(worker==null || mode=="demo" || error || state=="" || !state.Contains("等待声音"))return;
            bool active=(DateTime.Now-sound).TotalSeconds<2.6;
            Hint(active?(mode=="zoom"?AppName+" · 识别中":"播放设备 · 识别中"):state);
        };
        check.Start();
        return win;
    }
    Process NewProcess(string arg) {
        var process=new Process { StartInfo=new ProcessStartInfo {
            FileName=python, WorkingDirectory=folder,
            Arguments="-I -S -B -X utf8 -u caption.py "+arg,
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        }};
        process.StartInfo.EnvironmentVariables["ZC_TARGET_PROCESS"]=settings.Target;
        return process;
    }

    void Post(Action fn) {
        if(!closed && !win.Dispatcher.HasShutdownStarted)win.Dispatcher.BeginInvoke(fn);
    }

    void OpenHistory(){
        try{
            Directory.CreateDirectory(CaptionHistory.Folder);
            Process.Start(new ProcessStartInfo(CaptionHistory.Folder){UseShellExecute=true,Verb="open"});
        }catch{
            MessageBox.Show(win,"无法打开本地历史文件夹。请检查文件夹权限。\n"+CaptionHistory.Folder,
                "翻译历史",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    void HistoryStatus(bool failed){
        Get<TextBlock>("HistoryError").Visibility=failed?Visibility.Visible:Visibility.Collapsed;
        Get<Button>("History").ToolTip=failed?"历史未完整保存，请检查磁盘空间和文件夹权限。点击打开文件夹。":"打开本地翻译历史  Ctrl+H";
    }
    void BeginHistory(string arg){
        if(arg=="demo" || !settings.KeepHistory)return;
        HistoryStatus(false);
        CaptionHistory current=null;
        current=new CaptionHistory(Get<TextBlock>("SourceLabel").Text,failed=>
            Post(()=>{if(archive==current)HistoryStatus(failed);}));
        archive=current;
    }
    void EndHistory(){
        if(archive==null)return;
        archive.Dispose();
        HistoryStatus(archive.Failed);
        archive=null;
    }
    void Stop(){
        var p=worker;
        worker=null;
        if(p!=null) {
            try {if(!p.HasExited)p.Kill();} catch{}
            p.Dispose();
        }
        EndHistory();
        if(!closed) {Controls(false);SetIdle();}
    }
    string WorkerArgs(string arg){
        return arg+(enhance?" "+model+(speech?" --speech":"")+(context?"":" --no-context"):"");
    }
    void Launch(string arg) {
        if(worker!=null)return;
        if(enhance && (!settings.HasKey || !settings.Valid)){ShowSettings();return;}
        ResetLines();errCloud="";asrFallback=false;OnlineStatus("");
        var p=NewProcess(WorkerArgs(arg));
        BeginHistory(arg);
        worker=p;mode=arg;error=false;seen=false;state="";sound=DateTime.MinValue;
        Controls(true);Hint("启动中");
        Message(mode=="demo"?"Preparing a sample…":"Starting captions…",mode=="demo"?"正在准备合成语音示例…":"正在启动字幕…");
        p.OutputDataReceived+=delegate(object sender, DataReceivedEventArgs e) {
            string line=e.Data;
            Post(()=>{
                if(p!=worker)return;
                if(line!=null)ProcessLine(line);
                else {
                    worker=null;
                    EndHistory();
                    Controls(false);
                    if(!error && mode=="demo" && seen)Hint("试播结束");
                    else if(!error)Fail();
                    p.Dispose();
                }
            });
        };
        try {p.Start();p.BeginErrorReadLine();p.BeginOutputReadLine();}
        catch {Stop();Fail();}
    }
    void Fail(string problem="") {
        error=true;Hint("启动失败");
        if(!File.Exists(python))Message("找不到 Python 运行环境","请重新运行安装脚本，检查 Python 运行环境");
        else if(problem=="MicProblem" || mode=="mic")Message("无法使用麦克风","请检查 Windows 麦克风权限和默认输入设备，再重新开始。");
        else if(mode=="demo")Message("本地模型未能启动","请保留程序旁的 ZoomCaption 文件夹");
        else if(mode=="zoom" || mode=="mix")Message("无法连接 "+AppName+" 声音","可切换至应用所用的播放设备，再点「开始字幕」");
        else Message("无法读取播放设备","请重新选择耳机或扬声器，再点「开始字幕」");
    }
    void ProcessLine(string text) {
        string[] a=text.Split('\t');
        if(a.Length==0)return;
        if(a[0]=="FAIL") {Fail(a.Length>1?a[1]:"");return;}
        if(a.Length<2 || error)return;
        if(archive!=null)archive.Accept(a);
        switch(a[0]) {
            case "STATE":
                state=a[1];Hint(state);
                if(seen)break;
                if(state.StartsWith("等待打开 "))Message("Waiting for "+AppName+"…","请打开 "+AppName+"，有声音时会自动开始识别。");
                else if(state.Contains("等待声音")) {
                    seen=false;
                    idleText=mode=="mic"?"等待麦克风输入，请用英语说话。":mode=="mix"?"正在接收 "+AppName+" 和麦克风，建议使用耳机。":mode=="zoom"?"等待 "+AppName+" 播放声音":"等待所选设备播放英语";
                    Message("Listening for English…",idleText);
                } else if(mode!="demo")Message("English  →  简体中文",state+"…");
                break;
            case "ASR":
                asrFallback=a[1]=="local";
                OnlineStatus("");
                Hint(state);
                break;
            case "ROLLBACK":case "DISCARD":
                int cutoff;
                if(!int.TryParse(a[1],out cutoff))break;
                var discard=history.FindAll(r=>a[0]=="ROLLBACK"?int.Parse(r.Id)>=cutoff:r.Id==a[1] && !r.Final);
                if(discard.Count>0){
                    foreach(var old in discard){lines.Children.Remove(old.Body);history.Remove(old);}
                    if(history.Count==0){ResetLines();Message("Listening for English…",idleText);}
                    else Reflow();
                }
                break;
            case "DRAFT":case "FINAL":case "PART":case "DONEZH":
                UpdateRow(a);
                break;
            case "LEVEL":
                int v;
                if(int.TryParse(a[1],out v)){
                    if(v>5)sound=DateTime.Now;
                    for(int i=0;i<meter.Length;i++)meter[i].Opacity=(v>3+i*17)?1.0:.35;
                }
                break;
        }
    }
    [STAThread]
    public static int Main(string[] args){
        try {
            var app=new Application();
            var ui=new CaptionWindow();
            var window=ui.Create();
            return app.Run(window);
        } catch(Exception ex) {
            MessageBox.Show("无法打开字幕窗口。请确保程序和 ZoomCaption 文件夹放在一起。\n"+ex.Message,"英中字幕");
            return 1;
        }
    }
}
