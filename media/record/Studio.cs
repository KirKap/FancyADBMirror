using System;
using System.Windows;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FancyADBMirror.App;
using FancyADBMirror.Core;

public class StartupHook {
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string name,IntPtr a,IntPtr b,uint flags,uint access,IntPtr sa);
 [DllImport("user32.dll",SetLastError=true)] static extern bool SetThreadDesktop(IntPtr h);
 public static void Initialize(){
  try{
   Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", null);
   Environment.SetEnvironmentVariable("STUDIO_DESKTOP","FancyStudio"+Environment.ProcessId);
   var desk=CreateDesktop("FancyStudio"+Environment.ProcessId,0,0,0,0x1ff,0);
   if(desk==0)throw new Exception("desktop "+Marshal.GetLastWin32Error());
   var thread=new Thread(()=>{
    try{ if(!SetThreadDesktop(desk))throw new Exception("thread "+Marshal.GetLastWin32Error());Run();}
    catch(Exception e){File.WriteAllText("failure",e.ToString());}
   });
   thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
  }catch(Exception e){File.WriteAllText("failure",e.ToString());Environment.Exit(42);}
  Environment.Exit(0);
 }
 static void Run(){
  File.WriteAllText("assembly",typeof(App).Assembly.FullName+" "+typeof(App).Assembly.Location);
  var app=new Studio(){ShutdownMode=ShutdownMode.OnMainWindowClose};
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/FancyADBMirror;component/Themes/Styles.xaml")});
  app.Run();
 }
}
class RunMemory:IAutostartStore{
 string value;
 public string GetValue(string key)=>value;
 public void SetValue(string key,string s)=>value=s;
 public void DeleteValue(string key)=>value=null;
}
class Studio:App {
 static BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
 static object Get(object o,string n)=>o.GetType().GetField(n,flags)?.GetValue(o);
 static object Call(object o,string n,params object[] args)=>o.GetType().GetMethod(n,flags).Invoke(o,args);
 MainWindow main;
 protected override async void OnStartup(StartupEventArgs e){
  try{
   void Set(string k,object v)=>typeof(App).GetProperty(k).SetValue(this,v);
   Set("Store",new SettingsStore(Path.GetFullPath("settings.json"),Path.GetFullPath("fallback.json")));
   Set("Settings",Store.Load());
   Set("Autostart",new AutostartService(new RunMemory(),Environment.ProcessPath));
   var tm=typeof(App).Assembly.GetType("FancyADBMirror.App.ThemeManager");
   var parse=tm.GetMethod("ParsePreference",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
   tm.GetMethod("Init",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic).Invoke(null,new[]{parse.Invoke(null,new[]{Settings.Theme})});
   Loc.SetLanguage(Settings.Language,false);
   MainWindow=main=new MainWindow();
   typeof(App).GetField("_main",flags).SetValue(this,main);
   main.Show();
   await Task.Delay(1450);
   await Scene();
   main.Close();
  }catch(Exception ex){File.WriteAllText("failure",ex.ToString());Shutdown(42);}
 }
 static void Snap(string name, FrameworkElement root){
  root.UpdateLayout();
  var bmp=new RenderTargetBitmap((int)Math.Round(root.ActualWidth*2),(int)Math.Round(root.ActualHeight*2),192,192,PixelFormats.Pbgra32);
  var v=new DrawingVisual();
  using(var dc=v.RenderOpen())dc.DrawRectangle(new VisualBrush(root){Stretch=Stretch.None,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(root.RenderSize)},null,new Rect(root.RenderSize));
  bmp.Render(v);
  using var f=File.Create("shots/"+name+".png");var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));enc.Save(f);
 }
 static void Shot(string name,Window w){
  var root=(FrameworkElement)w.Content;
  Snap(name,root);
  var title=new TextBlock{Text=w.Title,FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.SemiBold,FontSize=14,Foreground=Brushes.Black};
  title.Measure(new Size(1500,40));title.Arrange(new Rect(0,0,title.DesiredSize.Width+4,24));Snap(name+"-title",title);
  using var log=new StreamWriter("shots/"+name+".txt");
  log.WriteLine(w.Title);
  log.WriteLine($"Bounds {w.Left:0} {w.Top:0} {w.ActualWidth:0} {w.ActualHeight:0}");
  void Walk(DependencyObject a){
   if(a is FrameworkElement e&&e.IsVisible&&(e is ButtonBase||e is TextBox||e is ComboBox||e.Name=="ThemePicker")){
    var p=e.TranslatePoint(new Point(e.ActualWidth/2,e.ActualHeight/2),root);
    log.WriteLine($"{e.Name} {p.X:0} {p.Y:0} {e.ActualWidth:0} {e.ActualHeight:0}");
   }
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(a);i++)Walk(VisualTreeHelper.GetChild(a,i));
  }
  Walk(root);
 }
 static async Task Wait(int ms=170)=>await Task.Delay(ms);
 static void Click(Window w,string n){
  var b=(ButtonBase)w.FindName(n);
  if(!b.IsVisible||!b.IsEnabled)throw new Exception("unavailable: "+n);
  if(b is RadioButton r)r.IsChecked=true;
  else b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
 }
 async Task<Window> Open(string button,string type){
  _=Dispatcher.BeginInvoke(new Action(()=>Click(main,button)));
  await Wait(500);
  return Windows.OfType<Window>().Single(w=>w.GetType().Name==type);
 }
 async Task Devices(string data,string shot){
  File.WriteAllText("devices",data);
  await (Task)Call(main,"RefreshAsync",true);
  await Wait(700);Shot(shot,main);
 }
 static void PopupShot(object o,string name){
  var p=(Popup)Get(o,"_popup");
  if(p.Child is FrameworkElement el&&el.ActualHeight>0)Snap(name,el);
 }
 async Task Tray(){
  var tray=Get(main,"_tray");
  var menu=(System.Windows.Forms.ContextMenuStrip)Get(tray,"_menu");
  menu.Show(100,100);await Wait(240);
  using var b=new System.Drawing.Bitmap(menu.Width,menu.Height);
  menu.DrawToBitmap(b,new System.Drawing.Rectangle(0,0,b.Width,b.Height));b.Save("shots/tray.png",System.Drawing.Imaging.ImageFormat.Png);
  using var ic=((System.Drawing.Icon)Get(tray,"_icon")).ToBitmap();ic.Save("shots/icon.png",System.Drawing.Imaging.ImageFormat.Png);
  menu.Close();
 }
 async Task First(){
  Shot("start",main);
  Call(main,"ToggleLanguageMenu");await Wait();
  var menu=Get(main,"_languageMenu");if(menu!=null){PopupShot(menu,"language");Call(menu,"Close");}
  Call(main,"PickLanguage","en");await Wait();Shot("english",main);
  var settings=await Open("SettingsButton","SettingsWindow");Shot("settings",settings);
  Click(settings,"TrayTab");await Wait();Shot("options",settings);
  var theme=settings.FindName("ThemePicker");
  Call(theme,"OpenMenu");await Wait();PopupShot(theme,"themes");
  Call(theme,"Pick",2);await Wait();Shot("darkSettings",settings);Shot("darkEnglish",main);
  Click(settings,"DisplayTab");await Wait();Shot("darkQuality",settings);
  Click(settings,"CancelButton");await Wait();
  Call(main,"ToggleLanguageMenu");await Wait();
  menu=Get(main,"_languageMenu");if(menu!=null){PopupShot(menu,"languageDark");Call(menu,"Close");}
  Call(main,"PickLanguage","ru");await Wait();Shot("dark",main);
  var wifi=await Open("ConnectButton","WifiWindow");Shot("pair",wifi);
  Click(wifi,"ConnectTab");await Wait();Shot("connect",wifi);
  foreach(var kv in new[]{("ConnectIpBox","192.168.1.24"),("ConnectPortBox","37851")}){
   var box=(TextBox)wifi.FindName(kv.Item1);box.Focus();
   foreach(char ch in kv.Item2){box.Text+=ch;box.CaretIndex=box.Text.Length;await Wait(20);Shot(kv.Item1+box.Text.Length,wifi);}
  }
  Click(wifi,"PrimaryActionButton");await Wait(1250);
  Shot("connected",main);
  Click(main,"DisconnectButton");await Wait(900);Shot("disconnected",main);
  const string wifi9="adb-DEMO9-Q7cD._adb-tls-connect._tcp\tdevice product:tokay model:Pixel_9 device:tokay transport_id:1\n";
  const string usb="DEMOUSB2408\tdevice usb:1-1 product:shiba model:Pixel_8 device:shiba transport_id:2\n";
  const string wifi8="adb-DEMO7-P3aN._adb-tls-connect._tcp\tdevice product:panther model:Pixel_7 device:panther transport_id:3\n";
  await Devices(wifi9,"mdns");
  await Devices(usb+wifi8,"multiple");
  Click(main,"RefreshButton");await Wait(640);Shot("choosePhone",main);
  var picker=await Open("ConnectButton","DevicePickerWindow");Shot("picker",picker);
  foreach(var item in (System.Collections.IEnumerable)Get(picker,"_rows")){
   var radio=(RadioButton)item.GetType().GetProperty("Radio").GetValue(item);
   if(((AdbDevice)radio.Tag).Serial.Contains("DEMOUSB"))radio.IsChecked=true;
  }
  await Wait();Shot("choose",picker);Click(picker,"SelectButton");await Wait(650);
  Shot("usb",main);
  Click(main,"ViewSegment");await Wait();Shot("view",main);
  Click(main,"ControlSegment");await Wait();Click(main,"MainActionButton");await Wait(1600);Shot("live",main);
  File.WriteAllText("move","");await Wait(620);
  Click(main,"ViewSegment");await Wait();Shot("next",main);
  Click(main,"MainActionButton");await Wait(1000);Shot("stop",main);
  Click(main,"ControlSegment");await Wait();Shot("ready",main);
  await Terminal(false);
 }
 async Task Terminal(bool again){
  var t=await Open("CommandLineButton","TerminalWindow");
  var input=(TextBox)t.FindName("InputBox");
  async Task Type(string cmd,string prefix){
   input.Text="";input.Focus();
   foreach(char ch in cmd){input.Text+=ch;input.CaretIndex=input.Text.Length;await Wait(18);Shot(prefix+input.Text.Length,t);}
  }
  async Task Action(string button,string shot,int ms=270){Click(t,button);await Wait(ms);Shot(shot,t);}
  if(again){
   Shot("restored",t);Call(t,"InsertSavedCommand",0,false);await Wait();Shot("reuse",t);
   await Action("RunButton","reused");t.Close();await Wait();Shot("final",main);
   Click(main,"MainActionButton");await Wait(1600);Shot("liveAgain",main);
   Click(main,"MainActionButton");await Wait(1100);Shot("end",main);
   await Tray();return;
  }
  Shot("welcome",t);
  await Type("wm size","type");await Action("SaveCommandButton","saved");await Action("RunButton","size");
  await Type("wm density","density");await Action("SaveCommandButton","saved2");await Action("RunButton","dpi");
  await Type("wmx size","bad");await Action("RunButton","error");
  Call(t,"UpdateInputHistoryByKey",true);await Wait();Shot("up",t);
  Call(t,"UpdateInputHistoryByKey",true);await Wait();Shot("up2",t);
  Call(t,"UpdateInputHistoryByKey",false);await Wait();Shot("down",t);
  await Action("HistoryButton","history");Call(t,"MoveHistoryPopupSelection",-1);await Wait();Shot("previous",t);
  Call(t,"ConfirmHistorySelection",new object[]{null});await Wait();Shot("insert",t);
  Call(t,"OpenDeleteConfirm",0);await Wait();Shot("delete",t);
  Call(t,"ConfirmDelete",0);await Wait();Shot("removed",t);
  Call(t,"InsertSavedCommand",0,false);await Wait();Shot("pasted",t);
  await Action("ClearButton","clean");
  await Type("logcat -s ActivityManager:I","log");await Action("RunButton","running",460);
  await Wait(1030);Shot("running2",t);await Wait(1050);Shot("running3",t);
  await Action("StopButton","stopped",500);
  t.Left+=30;t.Top+=20;t.Width-=94;t.Height-=62;await Wait(350);Shot("moved",t);
  t.Close();await Wait();
  var settings=await Open("SettingsButton","SettingsWindow");Shot("qualityRU",settings);
  var theme=settings.FindName("ThemePicker");Call(theme,"OpenMenu");await Wait();PopupShot(theme,"themesRU");
  Call(theme,"Pick",1);await Wait();Shot("qualityLight",settings);Shot("usbLight",main);
  Click(settings,"CancelButton");await Wait();Shot("beforeClose",main);
 }
 async Task Scene(){
  if(Environment.GetEnvironmentVariable("STUDIO_SCENE")=="first")await First();
  else {Shot("reboot",main);await Terminal(true);}
 }
}
