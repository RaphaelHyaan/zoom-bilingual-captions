using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

// One worker per real session. Completed rows outlive the small on-screen list.
sealed class CaptionHistory : IDisposable {
#if PREVIEW
    public static readonly string Folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"History");
#else
    public static readonly string Folder=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ZoomCaptionLocal","History");
#endif
    sealed class Entry {
        public string Time,English,Chinese;
        public bool Done;
    }
    sealed class Change {
        public string Kind,Text;
        public int Id;
        public DateTime Time;
    }
    readonly SortedDictionary<int,Entry> lines=new SortedDictionary<int,Entry>();
    readonly BlockingCollection<Change> changes=new BlockingCollection<Change>();
    readonly DateTime started=DateTime.Now;
    readonly Thread writer;
    readonly string source;
    readonly Action<bool> report;
    string path;
    public bool Failed {get;private set;}

    public CaptionHistory(string label,Action<bool> onChange) {
        source=label;
        report=onChange;
        writer=new Thread(WriteLoop){IsBackground=true,Name="Caption history"};
        writer.Start();
    }
    public void Accept(string[] fields) {
        string kind=fields[0];
        if(kind!="FINAL" && kind!="PART" && kind!="DONEZH" && kind!="ROLLBACK")return;
        int id;
        if(fields.Length<2 || !int.TryParse(fields[1],out id))return;
        if(kind!="ROLLBACK" && fields.Length<3)return;
        changes.Add(new Change{Kind=kind,Id=id,Text=fields.Length>2?fields[2]:"",Time=DateTime.Now});
    }
    bool Apply(Change c) {
        if(c.Kind=="ROLLBACK"){
            var removed=new List<int>();
            foreach(int key in lines.Keys)if(key>=c.Id)removed.Add(key);
            foreach(int key in removed)lines.Remove(key);
            return removed.Count>0;
        }
        if(c.Kind=="FINAL"){
            lines[c.Id]=new Entry{Time=c.Time.ToString("HH:mm:ss",CultureInfo.InvariantCulture),English=c.Text};
            return true;
        }
        Entry line;
        if(!lines.TryGetValue(c.Id,out line) || line.Done)return false;
        line.Chinese=c.Text;
        line.Done=c.Kind=="DONEZH";
        return line.Done;
    }
    void WriteLoop() {
        foreach(Change first in changes.GetConsumingEnumerable()){
            bool dirty=Apply(first);
            Change next;
            while(changes.TryTake(out next))dirty|=Apply(next);
            if(dirty)Save(false);
        }
        Save(true);
    }
    void Save(bool closing) {
        if(lines.Count==0 && path==null)return;
        string temp=null;
        bool failed=false;
        try{
            Directory.CreateDirectory(Folder);
            var body=new StringBuilder();
            body.Append("Zoom 英中字幕  ·  ").AppendLine(source);
            body.Append("开始  ").Append(started.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture));
            if(closing)body.Append("    结束  ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture));
            body.AppendLine();
            foreach(var line in lines.Values){
                body.AppendLine().Append("[").Append(line.Time).Append("]  ").AppendLine(line.English);
                if(line.Done)body.AppendLine(line.Chinese);
                else if(closing)body.Append(line.Chinese).AppendLine("（翻译未完成）");
            }
            // Replace only our own file after a complete snapshot has reached disk.
            temp=Path.Combine(Folder,"."+Guid.NewGuid().ToString("N")+".tmp");
            File.WriteAllText(temp,body.ToString(),new UTF8Encoding(true));
            if(path!=null && File.Exists(path)){
                File.Replace(temp,path,null);
            }else{
                string stem=started.ToString("yyyy-MM-dd HH.mm.ss",CultureInfo.InvariantCulture)+" - "+source;
                for(int n=1;;n++){
                    string next=Path.Combine(Folder,stem+(n==1?"":" ("+n+")")+".txt");
                    try{File.Move(temp,next);path=next;break;}
                    catch(IOException){if(!File.Exists(next))throw;}
                }
            }
            temp=null;
        }catch(Exception){
            failed=true;
        }finally{
            if(temp!=null)try{File.Delete(temp);}catch{}
        }
        if(failed!=Failed){
            Failed=failed;
            report(failed);
        }
    }
    public void Dispose() {
        changes.CompleteAdding();
        writer.Join();
        changes.Dispose();
    }
}
