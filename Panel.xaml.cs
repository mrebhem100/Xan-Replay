using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Linq;
using Forms=System.Windows.Forms;
namespace Replay;

public partial class Panel : Window
{
    record Source(string Label,string Filter);
    delegate bool Visit(nint h,nint param);
    [DllImport("user32")] static extern bool EnumWindows(Visit callback,nint param);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool IsWindow(nint h);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder t,int n);
    [DllImport("user32")] static extern nint MonitorFromPoint(System.Drawing.Point pt,int flags);
    [DllImport("user32")] static extern bool RegisterHotKey(nint h,int id,uint mods,uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint h,int id);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint h,int attr,ref int value,int size);
    readonly string clips=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"Xan Replay");
    readonly string config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"XanReplay","preferences.txt");
    readonly Forms.NotifyIcon tray=new(){Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),Text="Xan Replay"};
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(250)};
    nint handle;
    Recorder? rec;
    bool picking,saving;
    string savedCodec="Auto",inUse="";
    Task<string[]> finding=Task.FromResult(new[]{"CPU"});
    Key key=Key.F8;
    ModifierKeys mods=ModifierKeys.Control|ModifierKeys.Shift;
    [STAThread] public static int Main(string[] args){
        if(args.Length>0 && args[0]=="--test"){
            try{Test(args).GetAwaiter().GetResult();return 0;}
            catch(Exception ex){File.WriteAllText("test-error.txt",ex.ToString());return 1;}
        }
        return new Application().Run(new Panel());
    }
    static async Task Test(string[] args){
        using var r=new Recorder();
        if(args[1]=="encoders"){File.WriteAllLines("encoders.txt",await Recorder.FindEncoders());return;}
        await r.Record("",720,60,5,args[1],60,63);
        if(r.Stats.count!=120) throw new Exception("Rolling limit failed");
        foreach(int secs in new[]{30,60}) await r.Export(Path.GetFullPath($"probe-{secs}.mp4"),secs,false);
    }
    public Panel(){
        InitializeComponent();
        SizeChoice.ItemsSource=new[]{"1080p","720p","540p","480p"};
        Rate.ItemsSource=new[]{"60 fps","30 fps"};
        Codec.ItemsSource=new[]{"Auto","CPU"};
        Bitrate.ItemsSource=new[]{"12 Mbps","8 Mbps","5 Mbps","3 Mbps","2 Mbps"};
        LengthChoice.ItemsSource=new[]{"15 sec","30 sec","60 sec","2 min"};
        var boxes=new[]{SizeChoice,Rate,Codec,Bitrate,LengthChoice};
        foreach(var box in boxes)box.SelectedIndex=0;SizeChoice.SelectedItem="720p";Bitrate.SelectedItem="5 Mbps";LengthChoice.SelectedItem="60 sec";
        try {
            var values=File.ReadAllLines(config);
            for(int i=0;i<5;i++)if(boxes[i].Items.Contains(values[i]))boxes[i].SelectedItem=values[i];
            key=Enum.Parse<Key>(values[5]);mods=Enum.Parse<ModifierKeys>(values[6]);savedCodec=values[2];Chime.IsChecked=values.Length<8 || values[7]!="False";
        } catch(Exception){ }
        SourceInitialized+=(_,_)=>{
            handle=new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(Message);
            int dark=1; DwmSetWindowAttribute(handle,20,ref dark,4);   // dark title bar
            Refresh(this,new());
            KeyLabel();
            FindEncoders();
        };
        tray.DoubleClick+=(_,_)=>Restore();
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Show Xan Replay",null,(_,_)=>Restore());
        menu.Items.Add("Save clip",null,(_,_)=>SaveReplay(this,new()));
        menu.Items.Add("Stop buffering",null,(_,_)=>{TryStop();Restore();});
        tray.ContextMenuStrip=menu;
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized && rec!=null)Hide();};
        Closing+=(_,e)=>{if(saving){e.Cancel=true;Restore();Notice.Text="Finishing your clip…";}};
        Closed+=(_,_)=>{Stop();tray.Dispose();};
        LengthChoice.SelectionChanged+=(_,_)=>SaveLabel();SaveLabel();
        clock.Tick+=(_,_)=>UpdateStats();
        PreviewKeyDown+=Pick;
    }
    // The yellow button is the one to press next.
    void Highlight(System.Windows.Controls.Button main,System.Windows.Controls.Button other){
        main.Style=(Style)FindResource("Primary");
        other.Style=(Style)FindResource(typeof(System.Windows.Controls.Button));
    }
    void Restore(){Show();WindowState=WindowState.Normal;Activate();}
    void Refresh(object sender,RoutedEventArgs e){
        string? before=(Target.SelectedItem as Source)?.Filter;
        Target.Items.Clear();
        foreach(var screen in Forms.Screen.AllScreens){
            var b=screen.Bounds;
            var h=MonitorFromPoint(new(b.Left+b.Width/2,b.Top+b.Height/2),0);
            if(h!=0)Target.Items.Add(new Source($"Display {Target.Items.Count+1}   •   {b.Width} × {b.Height}"+(screen.Primary?"   (main)":""),$"hmonitor={h}"));
        }
        EnumWindows((h,_)=>{
            StringBuilder title=new(512);
            if(h!=handle && IsWindowVisible(h) && GetWindowText(h,title,512)>0 && title.ToString()!="Program Manager")
                Target.Items.Add(new Source("Window   •   "+title,$"hwnd={h}"));
            return true;
        },0);
        var all=Target.Items.Cast<Source>().ToList();
        Target.SelectedItem=all.Find(s=>s.Filter==before) ?? all.Find(s=>s.Label.EndsWith("(main)"));
    }
    int Seconds=>new[]{15,30,60,120}[LengthChoice.SelectedIndex];
    static int Number(System.Windows.Controls.ComboBox box)=>int.Parse(new string(((string)box.SelectedItem).TakeWhile(char.IsDigit).ToArray()));
    void SaveLabel(){Save.Content="Save last "+LengthChoice.SelectedItem;Meter.Maximum=Seconds;}
    async void FindEncoders(){
        finding=Recorder.FindEncoders();
        var found=await finding;
        var now=(string)Codec.SelectedItem;
        Codec.ItemsSource=new[]{"Auto"}.Concat(found).ToArray();
        Codec.SelectedItem=now=="Auto" && found.Contains(savedCodec)?savedCodec:now;
        if(rec==null)Codec.ToolTip=$"Auto uses {found[0]} on this PC. Only encoders that work here are listed.";
    }
    void KeyLabel()=>KeyButton.Content=new ModifierKeysConverter().ConvertToString(mods)+" + "+key;
    void ChangeKey(object sender,RoutedEventArgs e){picking=true;KeyButton.Content="Press shortcut…";}
    void Pick(object sender,KeyEventArgs e){
        if(!picking)return;
        e.Handled=true;
        Key k=e.Key==Key.System?e.SystemKey:e.Key;
        if(k!=Key.Escape){
            if(k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)return;
            if(Keyboard.Modifiers==ModifierKeys.None && (k<Key.F1 || k>Key.F24)){Notice.Text="Use a modifier or function key. Escape cancels.";return;}
            key=k;mods=Keyboard.Modifiers;
        }
        picking=false;KeyLabel();
    }
    nint Message(nint h,int m,nint w,nint l,ref bool done){
        if(m==0x312 && w==11){done=true;SaveReplay(this,new());}
        return 0;
    }
    async void StartStop(object sender,RoutedEventArgs e){
        if(rec!=null){TryStop();return;}
        if(Target.SelectedItem is not Source src){Notice.Text="Choose a display or window first.";return;}
        if(src.Filter.StartsWith("hwnd=") && !IsWindow(nint.Parse(src.Filter[5..]))){Notice.Text="Window closed. Refresh the source list.";return;}
        if(!RegisterHotKey(handle,11,(uint)mods|0x4000,(uint)KeyInterop.VirtualKeyFromKey(key))){Notice.Text="That shortcut is in use. Choose another.";return;}
        picking=false; KeyLabel();
        var current=rec=new Recorder();
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllLines(config,[(string)SizeChoice.SelectedItem,(string)Rate.SelectedItem,(string)Codec.SelectedItem,(string)Bitrate.SelectedItem,(string)LengthChoice.SelectedItem,key.ToString(),mods.ToString(),(Chime.IsChecked==true).ToString()]);
            Options.IsEnabled=false;Toggle.Content="Stop buffering";Highlight(Save,Toggle);
            State.Text="●  Starting capture";Notice.Text="Keep the selected window visible. Double-click the tray icon to return.";
            tray.Text="Xan Replay • Buffering";tray.Visible=true;clock.Start();
            var choice=(string)Codec.SelectedItem;
            var order=choice=="Auto"?await finding:[choice];
            for(int i=0;rec==current;i++){
                inUse=order[i];
                try{await current.Record(src.Filter,Number(SizeChoice),Number(Rate),Number(Bitrate),inUse,Seconds);break;}
                catch(Exception) when(rec==current && i+1<order.Length && current.Stats.count==0){ }   // Auto: try the next one
            }
        }catch(Exception ex){
            if(rec==current){Stop(); Notice.Text="Capture stopped. Try Refresh, or set Encoder to CPU. "+ex.Message;Restore();}
        }
    }
    void UpdateStats(){
        if(rec==null)return;
        var s=rec.Stats;
        if(s.count>0)State.Text="●  Buffering";
        Duration.Text=TimeSpan.FromSeconds(s.count/2).ToString(@"mm\:ss");
        Meter.Value=s.count/2.0;
        Info.Text=$"{inUse}   •   {s.bytes/1e6:F0} MB in RAM   •   {KeyButton.Content} to save";
        Save.IsEnabled=!saving && s.count>0;
    }
    async void SaveReplay(object sender,RoutedEventArgs e){
        if(rec==null || saving || rec.Stats.count==0)return;
        saving=true; Save.IsEnabled=false; Notice.Text="Saving…";
        try{
            var path=Path.Combine(clips,$"Replay {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}.mp4");
            var length=await rec.Export(path,Seconds);
            if(Chime.IsChecked==true)System.Media.SystemSounds.Asterisk.Play();
            Notice.Text=$"Saved {length:0.#} seconds   •   "+Path.GetFileName(path);
        }catch(Exception ex){Notice.Text="Could not save clip. "+ex.Message;}
        finally{saving=false;if(!IsVisible)tray.ShowBalloonTip(2500,"Xan Replay",Notice.Text,Forms.ToolTipIcon.Info);}
    }
    void TryStop(){if(saving)Notice.Text="Finishing your clip…";else Stop();}
    void Stop(){
        clock.Stop(); UnregisterHotKey(handle,11);
        rec?.Dispose();rec=null;tray.Visible=false;
        State.Text="○  Capture off";Duration.Text="00:00"; Meter.Value=0;
        Toggle.Content="Start buffering";Highlight(Toggle,Save);Options.IsEnabled=true;Save.IsEnabled=false;
        Info.Text="Video only  •  Buffer cleared";Notice.Text="Saved clips remain in your Videos folder.";
    }
    void Folder(object sender,RoutedEventArgs e){
        try{Directory.CreateDirectory(clips);Process.Start(new ProcessStartInfo(clips){UseShellExecute=true});}
        catch(Exception ex){Notice.Text=ex.Message;}
    }
}
