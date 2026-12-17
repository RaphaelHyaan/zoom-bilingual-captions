using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

sealed class Preferences {
#if PREVIEW
    static readonly string Dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"TestProfile");
#else
    static readonly string Dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ZoomCaptionLocal");
#endif
    static readonly string FilePath=Path.Combine(Dir,"preferences.ini");
    static readonly string KeyPath=Path.Combine(Dir,"openai.dpapi");
    public bool HasKey {get{return File.Exists(KeyPath);}}
    public bool ProxyEnabled,KeepHistory;
    public string Proxy="",Target="Zoom.exe";
    public string AppName {get{return Path.GetFileNameWithoutExtension(Target);}}
    public bool Valid=true;

    static string ProcessName(string input){
        string name=input.Trim();
        if(!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))name+=".exe";
        if(name.Length<=4 || name.Length>100 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
           name.IndexOf('=')>=0 || name[0]=='.' || name.Contains(".."))
            throw new FormatException("请输入应用进程名，例如 Zoom.exe。");
        return name;
    }
    static string Address(string input){
        string value=input.Trim();
        if(!value.Contains("://"))value="http://"+value;
        Uri uri;
        if(!Uri.TryCreate(value,UriKind.Absolute,out uri) || uri.Scheme!="http" ||
           uri.Host=="" || uri.Port<=0 || uri.UserInfo!="" || uri.AbsolutePath!="/" ||
           uri.Query!="" || uri.Fragment!="" || !Regex.IsMatch(value,@":\d{1,5}/?$") ||
           Regex.IsMatch(value,@"[\s\\@]"))
            throw new FormatException("请输入 HTTP 代理的主机和端口，不要包含账号、密码或路径。");
        return "http://"+uri.Host+":"+uri.Port;
    }
    public static Preferences Load(){
        var p=new Preferences();
        try{
            if(!File.Exists(FilePath)){p.Valid=!p.HasKey;return p;}
            var map=new Dictionary<string,string>();
            foreach(string line in File.ReadAllLines(FilePath)){
                int cut=line.IndexOf('=');
                if(cut>0)map[line.Substring(0,cut)]=line.Substring(cut+1);
            }
            p.Target=ProcessName(map["target"]);
            p.KeepHistory=map["history"]=="1";
            p.ProxyEnabled=map["proxy_enabled"]=="1";
            p.Proxy=map["proxy"]==""?"":Address(map["proxy"]);
            if((!p.ProxyEnabled && map["proxy_enabled"]!="0") || (p.ProxyEnabled && p.Proxy==""))p.Valid=false;
        }catch{p.Valid=false;}
        return p;
    }
    static void WriteAtomic(string path,byte[] data){
        string tmp=Path.Combine(Dir,Path.GetRandomFileName());
        try{
            File.WriteAllBytes(tmp,data);
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public void Save(string app,string address,bool enabled,bool history,string secret,bool forget){
        string target=ProcessName(app);
        string proxy=enabled?Address(address):Proxy;
        byte[] protectedKey=null;
        if(!forget && secret!=""){
            if(!Regex.IsMatch(secret,@"^sk-[A-Za-z0-9_-]{30,500}$"))throw new FormatException("请检查 API 密钥的格式。");
            byte[] bytes=Encoding.ASCII.GetBytes(secret);
            try{protectedKey=ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);}
            finally{Array.Clear(bytes,0,bytes.Length);}
        }
        Directory.CreateDirectory(Dir);
        var content="target="+target+"\nhistory="+(history?"1":"0")+"\nproxy_enabled="+(enabled?"1":"0")+"\nproxy="+proxy+"\n";
        WriteAtomic(FilePath,Encoding.UTF8.GetBytes(content));
        if(protectedKey!=null)WriteAtomic(KeyPath,protectedKey);
        if(forget && HasKey)File.Delete(KeyPath);
        Target=target;KeepHistory=history;Proxy=proxy;ProxyEnabled=enabled;Valid=true;
    }
}

partial class CaptionWindow {
    Preferences settings=Preferences.Load();
    string AppName {get{return settings.AppName;}}
    string SourceName(string key){
        return key=="zoom"?"仅 "+AppName:key=="mic"?"麦克风":key=="mix"?AppName+" + 麦克风":key=="default"?"系统声音":"指定设备";
    }
    void PickApp(Button anchor,TextBox input){
        var names=new SortedSet<string>(StringComparer.OrdinalIgnoreCase){"Zoom.exe"};
        int pid;
        using(var current=Process.GetCurrentProcess())pid=current.Id;
        foreach(var p in Process.GetProcesses()){
            using(p)try{
                if(p.MainWindowHandle!=IntPtr.Zero && p.Id!=pid)
                    names.Add(p.ProcessName+".exe");
            }catch{}
        }
        var list=OpenMenu(anchor,"运行中的应用");
        foreach(string name in names){
            string value=name;
            var choice=Option(value,()=>{input.Text=value;popup.IsOpen=false;});
            if(value.Equals(input.Text,StringComparison.OrdinalIgnoreCase))choice.SetResourceReference(Button.BackgroundProperty,"Hover");
            list.Children.Add(choice);
        }
        popup.IsOpen=true;
    }
    void ShowSettings(){
        if(worker!=null)return;
        if(popup!=null)popup.IsOpen=false;
        Window d;
        using(var f=File.OpenRead(Path.Combine(folder,"settings.xaml")))d=(Window)XamlReader.Load(f);
        d.Owner=win;
        ((ScrollViewer)d.FindName("SettingsScroll")).MaxHeight=Math.Max(145,SystemParameters.WorkArea.Height-245);
        var input=(PasswordBox)d.FindName("KeyInput");
        var hint=(TextBlock)d.FindName("KeyHint");
        var remove=(Button)d.FindName("RemoveKey");
        var proxyOn=(CheckBox)d.FindName("UseProxy");
        var proxy=(TextBox)d.FindName("ProxyInput");
        var target=(TextBox)d.FindName("Target");
        var historyBox=(CheckBox)d.FindName("KeepHistory");
        var validation=(TextBlock)d.FindName("Validation");
        var hasKey=settings.HasKey;
        bool forget=false;
        Action redraw=()=>{
            remove.Visibility=hasKey?Visibility.Visible:Visibility.Collapsed;
            remove.Content=forget?"撤销移除":"移除";
            hint.Text=forget?"保存后移除本机密钥":hasKey?"已配置，留空保留现有密钥":"输入 API 密钥";
            input.IsEnabled=!forget;
            hint.Visibility=input.Password.Length==0?Visibility.Visible:Visibility.Collapsed;
            proxy.IsEnabled=proxyOn.IsChecked==true;
            ((Border)d.FindName("ProxyFrame")).Opacity=proxy.IsEnabled?1:.52;
            ((TextBlock)d.FindName("ProxyHint")).Visibility=proxy.Text==""?Visibility.Visible:Visibility.Collapsed;
        };
        proxy.Text=settings.Proxy;
        proxyOn.IsChecked=settings.ProxyEnabled;
        target.Text=settings.Target;
        historyBox.IsChecked=settings.KeepHistory;
        input.PasswordChanged+=delegate{redraw();};
        remove.Click+=delegate{forget=!forget;input.Clear();redraw();};
        proxyOn.Click+=delegate{redraw();if(proxy.IsEnabled)proxy.Focus();};
        proxy.TextChanged+=delegate{redraw();};
        ((Button)d.FindName("Apps")).Click+=delegate{PickApp((Button)d.FindName("Apps"),target);};
        ((DockPanel)d.FindName("TitleBar")).MouseLeftButtonDown+=(s,e)=>{if(e.ButtonState==MouseButtonState.Pressed)d.DragMove();};
        ((Button)d.FindName("Apply")).Click+=delegate{
            try{
                settings.Save(target.Text,proxy.Text,proxyOn.IsChecked==true,historyBox.IsChecked==true,input.Password.Trim(),forget);
                d.DialogResult=true;
            }catch(Exception ex){
                validation.Text=ex is FormatException?ex.Message:"无法保存设置，请检查当前账户的文件权限。";
                validation.Visibility=Visibility.Visible;
            }
        };
        d.Closed+=delegate{input.Clear();if(popup!=null)popup.IsOpen=false;};
        redraw();
        if(d.ShowDialog()!=true)return;
        if(!settings.HasKey)enhance=false;
        Get<TextBlock>("SourceLabel").Text=SourceName(selected);
        source.ToolTip=SourceName(selected);
        SavePrefs();SetIdle();
    }
}
