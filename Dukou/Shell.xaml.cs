using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms=System.Windows.Forms;
namespace Dukou;
public class Item {
 public static bool Dark=false;
 public string File{get;set;}
 public int Mode{get;set;}
 public bool ExitOnFault{get;set;}
 public long ExpiresAt{get;set;}
 [JsonIgnore] public string Name=>Path.GetFileNameWithoutExtension(File);
 [JsonIgnore] public string Status=>Mode switch {1=>"限制直连",2=>"阻止出站",_=>"跟随系统"};
 [JsonIgnore] public string Color=>Mode switch{1=>(Dark?"#6FD3B8":"#116758"),2=>(Dark?"#E8928C":"#A7332B"),_=>(Dark?"#9AA6AD":"#697982")};
 [JsonIgnore] public ImageSource Icon{get{try{using var i=System.Drawing.Icon.ExtractAssociatedIcon(File);var b=Imaging.CreateBitmapSourceFromHIcon(i.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());b.Freeze();return b;}catch{return null;}}}}
public partial class Shell:Window {
 readonly List<Item> items=new();
 readonly Forms.NotifyIcon tray=new(){Text="渡口 · 应用网络管理",Icon=System.Drawing.SystemIcons.Shield};
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(Core.Settings.IntervalSeconds)};
 bool busy,applying,regionReady,resumeAsked;int bad;string previous="";string lastCheck="";
 RuleInfo[] rules;Dictionary<string,RuleInfo> ruleByKey=new();
 UndoInfo lastUndo;
 readonly HashSet<Item> expireAsked=new(); // 到期后已请求过解除的条目：每次运行只弹一次管理员窗口
 class UndoInfo{public string File;public int Mode;public bool ExitOnFault;public long ExpiresAt;}
 Item Current=>Rows.SelectedItem as Item;
 [STAThread] public static int Main(string[] a){
  Directory.CreateDirectory(Core.Root);
  try{
   if(a.Length==3&&a[0]=="--rule"){if(!int.TryParse(a[2],out int mode)){File.AppendAllText(Core.Log,DateTime.Now+" 规则参数无效: "+a[2]+Environment.NewLine);return 11;}return Core.Set(a[1],mode);}
   if(a.Contains("--pauseall"))return Core.RemoveAllRules();
   if(a.Contains("--restoreall"))return Core.RestoreAllRules();
   if(a.Contains("--status"))return StatusCli();
   if(a.Contains("--test")){
    var t=new Shell();string one=Core.Settings.ActiveRegion;string other=Core.Settings.ExpectedRegions.FirstOrDefault(x=>x!=one)??"US";
    if(!Ready(one,"Mihomo v1",true)||Ready(other,"Mihomo v1",true)||Ready(one,"接口不可用",true)||Ready(one,"Mihomo v1",false))return 9;
    if(!Core.RegionOk(Core.JoinRegions(one,one))||Core.RegionOk(Core.JoinRegions(one,""))||Core.RegionOk(Core.JoinRegions("",one))||Core.RegionOk(Core.JoinRegions(one,other))||Core.RegionOk(Core.JoinRegions("","")))return 9;
    if(Core.Expired(0)||Core.Expired(-Core.Boot)||Core.Expired(-Core.Boot+TimeSpan.TicksPerSecond*5)||!Core.Expired(-Core.Boot+TimeSpan.TicksPerMinute*5))return 7;
    for(int j=0;j<3;j++){t.Mode.SelectedIndex=j;if(!((ComboBoxItem)t.Mode.SelectedItem).Content.ToString().Contains("（")||string.IsNullOrEmpty(t.Help.Text))return 8;}if(a.Contains("--claude"))t.ToClaude(null,null);var panel=(FrameworkElement)t.Content;panel.Measure(new Size(1010,666));panel.Arrange(new Rect(0,0,1010,666));panel.UpdateLayout();
    var b=new System.Windows.Media.Imaging.RenderTargetBitmap(1010,666,96,96,PixelFormats.Pbgra32);b.Render(panel);var e=new System.Windows.Media.Imaging.PngBitmapEncoder();e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));using(var o=File.Create(Path.Combine(Core.Root,"preview.png")))e.Save(o);
    int count=0;foreach(var f in Directory.GetFiles(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"*.lnk"))try{Core.Resolve(f);count++;}catch{}
    var rr=Core.ReadRules();
    File.WriteAllText(Path.Combine(Core.Root,"test.txt"),count+" links / "+Task.Run(()=>Core.Region()).Result+" / "+Task.Run(Core.Version).Result+" / dry "+Core.Set(Path.Combine(AppContext.BaseDirectory,"Dukou.exe"),1,true)+" / active "+Core.Settings.ActiveRegion+" / regions "+string.Join(",",Core.Settings.ExpectedRegions)+" / port "+Core.Settings.ProxyPort+" / dukou-rules "+(rr==null?"unreadable":rr.Length.ToString()));t.tray.Dispose();return 0;}
   using var mutex=new Mutex(true,@"Local\DukouMain",out bool first);
   if(!first){EventWaitHandle.OpenExisting(@"Local\DukouShow").Set();return 0;}
   using var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DukouShow");
   var app=new Application();var w=new Shell();ThreadPool.RegisterWaitForSingleObject(show,(_,_)=>w.Dispatcher.BeginInvoke(new Action(w.Restore)),null,-1,false);
   return app.Run(w);
  }catch(Exception ex){File.AppendAllText(Core.Log,DateTime.Now+" "+ex.Message+Environment.NewLine);if(a.Length==0)MessageBox.Show(ex.Message,"渡口");return 10;}
 }
 static int StatusCli(){
  var o=new Dictionary<string,object>{["settings"]=Core.Settings,["region"]=Task.Run(()=>Core.Region()).Result,["core"]=Task.Run(Core.Version).Result,["rules"]=Core.ReadRules()};
  File.WriteAllText(Path.Combine(Core.Root,"status.json"),JsonSerializer.Serialize(o,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
  return 0;
 }
 static string PathOf(Process p){try{return p.MainModule?.FileName;}catch{return null;}finally{p.Dispose();}}
 static long ComputeExpiry(int idx){switch(idx){case 1:return DateTime.Now.AddMinutes(30).Ticks;case 2:return DateTime.Now.AddMinutes(60).Ticks;case 3:return -Core.Boot;default:return 0;}}
 static string ExpiryText(long e){if(e==0)return "永久";if(e<0)return "本次开机内有效";var left=TimeSpan.FromTicks(e-DateTime.Now.Ticks);return left.TotalSeconds<=0?"已到期":(left.TotalMinutes>=1?((int)left.TotalMinutes+" 分钟后恢复"):((int)left.TotalSeconds+" 秒后恢复"));}
 static string ExpiryTextLong(long e){if(e==0)return "永久生效";if(e<0)return "本次开机内有效，重启后恢复";return "至 "+new DateTime(e).ToString("HH:mm")+"（"+ExpiryText(e)+"）";}
 public Shell(){
  InitializeComponent();ApplyTheme();InitRegions();
  StopBad.Content="连续两次异常时，请它正常退出";
  if(File.Exists(Core.Store))items.AddRange(JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(Core.Store))??new());
  else{
   var paths=Process.GetProcesses().Where(p=>new[]{"claude","msedge","chrome","qq","weixin","wechat","codex","firefox","code","spotify"}.Contains(p.ProcessName.ToLowerInvariant())).Select(PathOf).Where(p=>Core.Allowed(p)&&File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase);
   foreach(var p in paths)items.Add(new Item{File=p});
  }
  UpdateList(items.FirstOrDefault());DetectClaude(null,null);
  tray.DoubleClick+=(_,_)=>Restore();var menu=new Forms.ContextMenuStrip();menu.Items.Add("打开渡口",null,(_,_)=>Restore());menu.Items.Add("退出",null,(_,_)=>Close());tray.ContextMenuStrip=menu;
  Loaded+=async(_,_)=>{tray.Visible=true;timer.Tick+=Refresh;timer.Start();NetworkChange.NetworkAddressChanged+=Changed;SystemEvents.UserPreferenceChanged+=PrefChanged;ApplyPauseUi();await Check();};
  Closing+=(_,e)=>{if(applying||items.Any(x=>x.ExitOnFault)&&MessageBox.Show("退出将停止异常监测，防火墙规则仍然生效。继续退出？","渡口",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)e.Cancel=true;};
  Closed+=(_,_)=>{NetworkChange.NetworkAddressChanged-=Changed;SystemEvents.UserPreferenceChanged-=PrefChanged;timer.Stop();tray.Dispose();};
 }
 void PrefChanged(object s,Microsoft.Win32.UserPreferenceChangedEventArgs e){if(e.Category==Microsoft.Win32.UserPreferenceCategory.General)Dispatcher.BeginInvoke(new Action(()=>{ApplyTheme();UpdateList(Current);}));}
 void ApplyTheme(){
  bool dark;try{using var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");dark=(k?.GetValue("AppsUseLightTheme") is int v)&&v==0;}catch{dark=false;}
  Item.Dark=dark;
  void S(string key,string hex){if(Resources[key] is SolidColorBrush b)b.Color=(Color)ColorConverter.ConvertFromString(hex);}
  if(dark){S("WndBg","#1E2226");S("WndFg","#E4E9EC");S("PanelBg","#262B30");S("PanelBg2","#22272B");S("HeadBg","#2A3036");S("LineBrush","#3A4248");S("Muted","#9AA6AD");S("SelBg","#1F3D38");S("ResultFg","#E0A66B");S("InputBg","#2E343A");}
  else{S("WndBg","#FAFBFC");S("WndFg","#1B292F");S("PanelBg","#FFFFFF");S("PanelBg2","#F7F9FA");S("HeadBg","#F5F7F8");S("LineBrush","#DAE1E4");S("Muted","#65757E");S("SelBg","#E2F1ED");S("ResultFg","#905121");S("InputBg","#FFFFFF");}
 }
 void InitRegions(){
  regionReady=false;RegionBox.Items.Clear();
  foreach(var c in Core.Settings.ExpectedRegions)RegionBox.Items.Add(new ComboBoxItem{Content=Core.RegionName(c),Tag=c});
  RegionBox.SelectedItem=RegionBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x=>(string)x.Tag==Core.Settings.ActiveRegion);
  regionReady=true;
 }
 void RegionChanged(object o,SelectionChangedEventArgs e){
  if(!regionReady||RegionBox.SelectedItem is not ComboBoxItem it)return;
  var code=(string)it.Tag;if(code==Core.Settings.ActiveRegion)return;
  Core.SetActiveRegion(code);Note("允许地区 · "+Core.RegionName(code)+" ("+code+")");Health.Text="正在检查本机代理";_=Check();
 }
 void ApplyPauseUi(){
  var until=Core.Settings.PauseUntil;
  PauseState.Text=until<=0?"":(DateTime.Now.Ticks>=until?"暂停已到点，限制还没恢复，请点「恢复限制」":"已暂停全部限制 · 至 "+new DateTime(until).ToString("HH:mm")+" 自动恢复");
 }
 async void Pause15(object o,RoutedEventArgs e)=>await Pause(15);
 async void Pause30(object o,RoutedEventArgs e)=>await Pause(30);
 async Task Pause(int minutes){
  if(MessageBox.Show("暂停全部限制 "+minutes+" 分钟？\n\n会删除渡口写入的全部防火墙规则，暂停期间所有应用恢复跟随系统；到点自动恢复，也可随时点「恢复限制」。\n此操作需要管理员权限。","暂停全部限制",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  try{
   var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--pauseall");
   using var child=Process.Start(p);await child.WaitForExitAsync();if(child.ExitCode!=0)throw new Exception("未能暂停，错误码 "+child.ExitCode);
   Core.Settings.PauseUntil=DateTime.Now.AddMinutes(minutes).Ticks;resumeAsked=false;Core.SaveSettings();ApplyPauseUi();Note("已暂停全部限制 · "+minutes+" 分钟");
   RefreshAudit();
  }catch(Exception ex){Result.Text=ex.Message;}
 }
 async void ResumeAll(object o,RoutedEventArgs e)=>await Resume(true);
 async Task Resume(bool manual){
  try{
   var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--restoreall");
   using var child=Process.Start(p);await child.WaitForExitAsync();if(child.ExitCode!=0)throw new Exception("未能恢复，错误码 "+child.ExitCode);
   Core.Settings.PauseUntil=0;Core.SaveSettings();ApplyPauseUi();Note(manual?"已恢复全部限制":"暂停到期 · 已自动恢复限制");RefreshAudit();
  }catch(Exception ex){
   ApplyPauseUi();
   if(manual){Result.Text=ex.Message;return;}
   Note("暂停到期 · 未能自动恢复限制："+ex.Message);tray.ShowBalloonTip(4000,"渡口","暂停已到点，但限制还没恢复。请打开渡口点「恢复限制」。",Forms.ToolTipIcon.Warning);
  }
 }
 void Changed(object o,EventArgs e)=>Dispatcher.BeginInvoke(new Action(()=>{Note("网卡地址变化，复查出口");Refresh(null,null);}));
 void Restore(){Show();WindowState=WindowState.Normal;Activate();}
 void HideTray(object sender,RoutedEventArgs e)=>Hide();
 void Note(string s){try{if(File.Exists(Core.Log)&&new FileInfo(Core.Log).Length>Core.Settings.LogMaxBytes)File.Move(Core.Log,Core.Log+".old",true);File.AppendAllText(Core.Log,DateTime.Now.ToString("MM-dd HH:mm:ss")+"    "+s+Environment.NewLine);}catch{}}
 void Save(){File.WriteAllText(Core.Store+".tmp",JsonSerializer.Serialize(items));File.Move(Core.Store+".tmp",Core.Store,true);}
 void AddPath(string f){
  try{var path=Core.Resolve(f);if(f.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)&&MessageBox.Show("此快捷方式指向以下程序。规则将针对该路径的全部实例生效，不会运行快捷方式或使用其参数。\n\n"+path+"\n\n添加此程序？","确认目标程序",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;var i=items.FirstOrDefault(x=>x.File.Equals(path,StringComparison.OrdinalIgnoreCase));if(i==null){i=new(){File=path};items.Add(i);Save();}Filter.Clear();UpdateList(i);Rows.ScrollIntoView(i);Result.Text=path;}
  catch(Exception ex){MessageBox.Show(ex.Message,"无法添加");}
 }
 void Add(object o,RoutedEventArgs e){var d=new Microsoft.Win32.OpenFileDialog{InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),DereferenceLinks=false,Filter="程序和快捷方式|*.exe;*.lnk"};if(d.ShowDialog(this)==true)AddPath(d.FileName);}
 void Running(object o,RoutedEventArgs e){
 var paths=Process.GetProcesses().Select(PathOf).Where(Core.Allowed).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>Path.GetFileName(p)).ToList();
 var w=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Title="选择正在运行的应用",Width=670,Height=480};var panel=new DockPanel{Margin=new Thickness(15)};var list=new ListBox();var find=new TextBox{Padding=new Thickness(9),Margin=new Thickness(0,0,0,10)};var ok=new Button{Content="添加所选应用",Margin=new Thickness(0,10,0,0),IsDefault=true};DockPanel.SetDock(find,Dock.Top);DockPanel.SetDock(ok,Dock.Bottom);panel.Children.Add(find);panel.Children.Add(ok);panel.Children.Add(list);w.Content=panel;
 void Fill(){list.ItemsSource=paths.Where(p=>p.Contains(find.Text,StringComparison.OrdinalIgnoreCase)).ToArray();}
 Fill();find.TextChanged+=(_,_)=>Fill();ok.Click+=(_,_)=>{if(list.SelectedItem!=null)w.DialogResult=true;};list.MouseDoubleClick+=(_,_)=>{if(list.SelectedItem!=null)w.DialogResult=true;};if(w.ShowDialog()==true)AddPath((string)list.SelectedItem);
 }
 void Audit(){rules=Core.ReadRules();ruleByKey=new();if(rules!=null)foreach(var r in rules)ruleByKey[r.Name]=r;}
 string RuleState(Item a){
  if(a==null)return "";
  if(rules==null)return "规则状态：读不到本机防火墙（以管理员身份运行可核对）";
  ruleByKey.TryGetValue(Core.Key(a.File),out var r);
  if(a.Mode==0)return r==null?"规则状态：未设置限制":"规则状态：发现残留规则，建议清理";
  if(!File.Exists(a.File))return r==null?"规则状态：程序已不存在，无残留规则":"规则状态：程序已不存在，残留规则待清理";
  if(r==null)return "规则状态：防火墙里找不到（被移除或从未写入），点「应用规则」重写";
  bool all=a.Mode==2;
  bool remoteOk=all?r.Remote=="*":!string.IsNullOrEmpty(r.Remote)&&!r.Remote.Contains("*")&&r.Remote.Contains("126.255.255.255");
  if(!r.Enabled||r.Action!=0||!remoteOk)return "规则状态：与所选模式不符，点「应用规则」修复";
  return "规则状态：已生效";
 }
 string OrphanText(){
  if(rules==null)return "";
  var orphans=rules.Where(r=>!items.Any(x=>Core.Key(x.File)==r.Name)).ToArray();
  return orphans.Length==0?"":"发现 "+orphans.Length+" 条渡口规则没有对应应用（残留），会一直生效。";
 }
 void RefreshAudit(){Audit();Actual.Text=RuleState(Current);DetailInfo.Text=DetailLine(Current);var o=OrphanText();OrphansText.Text=o;Orphans.Visibility=o==""?Visibility.Collapsed:Visibility.Visible;}
 string DetailLine(Item a){
  var s="上次检测 "+(string.IsNullOrEmpty(lastCheck)?"—":lastCheck)+" · 允许地区 "+Core.ActiveName+" · 连续异常 "+bad+" 次";
  if(a!=null&&a.ExpiresAt!=0)s+=" · 有效期 "+(a.Mode!=0&&Core.Expired(a.ExpiresAt)?"已到期，限制还没解除。选「跟随系统」再点「应用规则」即可解除":ExpiryTextLong(a.ExpiresAt));
  return s;
 }
 void CleanOrphans(object o,RoutedEventArgs e){
  if(rules==null)return;
  var orphans=rules.Where(r=>!items.Any(x=>Core.Key(x.File)==r.Name)).ToArray();
  if(orphans.Length==0)return;
  if(MessageBox.Show("将删除 "+orphans.Length+" 条没有对应应用的渡口防火墙规则，删除后这些程序恢复跟随系统。继续？","清理残留规则",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  int done=0,failed=0;
  foreach(var r in orphans){
   var app=r.ApplicationName;
   if(string.IsNullOrEmpty(app)){failed++;continue;}
   try{var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--rule");p.ArgumentList.Add(app);p.ArgumentList.Add("0");using var child=Process.Start(p);child.WaitForExit();if(child.ExitCode==0)done++;else failed++;}catch{failed++;}
   if(failed>0)break;
  }
  Audit();RefreshAudit();Result.Text="已清理 "+done+" 条"+(failed>0?"，失败 "+failed+" 条":"");
 }
 void UpdateList(Item i){Hint.Visibility=Filter.Text==""?Visibility.Visible:Visibility.Hidden;Rows.ItemsSource=items.Where(x=>x.File.Contains(Filter.Text,StringComparison.OrdinalIgnoreCase)).ToArray();Rows.SelectedItem=i;if(Current==null&&Rows.Items.Count>0)Rows.SelectedIndex=0;Bind();}
 void Search(object o,TextChangedEventArgs e){if(Rows!=null)UpdateList(Current);}
 void Select(object o,SelectionChangedEventArgs e){if(Mode!=null)Bind();}
 void Bind(){
  var a=Current;TitleText.Text=a?.Name??"添加本机应用";Mode.IsEnabled=ApplyBtn.IsEnabled=a!=null;Mode.SelectedIndex=a?.Mode??0;StopBad.IsChecked=a?.ExitOnFault??false;RemoveBtn.IsEnabled=a!=null;Result.Text="";Duration.IsEnabled=a!=null;
  if(Duration!=null)Duration.SelectedIndex=a==null||a.ExpiresAt==0?0:(a.ExpiresAt<0?3:(a.ExpiresAt-DateTime.Now.Ticks<=TimeSpan.FromMinutes(30).Ticks?1:2));
  UndoBtn.IsEnabled=lastUndo!=null;Explain(null,null);RefreshAudit();
 }
 void Explain(object o,SelectionChangedEventArgs e){if(Help==null)return;StopBad.IsEnabled=Mode.SelectedIndex==1;if(!StopBad.IsEnabled)StopBad.IsChecked=false;Help.Text=Mode.SelectedIndex switch{1=>"不让它直接连外网。它得自己会用本机代理，比如 Clash，否则可能上不了网。勾选上面一项后，连续两次没确认是"+Core.ActiveName+"出口，就会请求它关闭窗口。",2=>"不让它新建对外连接。已连上的可能还在，建议重开应用。它仍可能通过本机代理联网，其他程序不受影响。",_=>Current==null?"选择桌面快捷方式、EXE 或正在运行的程序。":"电脑平时怎么上网，它就怎么上网。想取消渡口对它的限制，选这个再点「应用规则」。"};}
 void Remove(object o,RoutedEventArgs e){
  var a=Current;if(a==null)return;
  string text=a.Mode==0?"从列表中移除「"+a.Name+"」？不会改动防火墙。":"从列表中移除「"+a.Name+"」？会同时删除它的防火墙规则（如有），恢复跟随系统。";
  if(MessageBox.Show(text,"移除应用",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  try{
   if(a.Mode!=0){
    var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--rule");p.ArgumentList.Add(a.File);p.ArgumentList.Add("0");
    using var child=Process.Start(p);child.WaitForExit();if(child.ExitCode!=0)throw new Exception("未能删除防火墙规则，错误码 "+child.ExitCode);
   }
   Note(a.Name+" · 已移除"+(a.Mode!=0?"并清除规则":""));items.Remove(a);lastUndo=null;Save();UpdateList(null);
  }catch(Exception ex){Result.Text=ex.Message;}
 }
 async void Apply(object o,RoutedEventArgs e){
  var a=Current;if(a==null||applying)return;int m=Mode.SelectedIndex;bool k=m==1&&StopBad.IsChecked==true;long exp=ComputeExpiry(Duration.SelectedIndex);
  string oldText=a.Mode==0?"跟随系统":(a.Mode==1?"限制直连":"阻止出站");
  string newText=m==0?"跟随系统":(m==1?"限制直连":"阻止出站");
  string fw=m==0?"删除规则（如有）":(a.Mode==0?"新建出站规则":"更新出站规则");
  string preview="即将变更：\n\n程序：\n"+a.File+"\n\n规则："+oldText+" → "+newText+"\n防火墙："+fw+"\n有效期："+ExpiryTextLong(exp)+(k?"\n异常时：请求应用正常退出":"")+"\n\n需要管理员权限确认，作用于该路径的全部实例。";
  if(MessageBox.Show(preview,"确认网络规则",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  applying=true;IsEnabled=false;
  try{
   var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--rule");p.ArgumentList.Add(a.File);p.ArgumentList.Add(m.ToString());
   using var child=Process.Start(p);await child.WaitForExitAsync();if(child.ExitCode!=0)throw new Exception("未能确认规则，请检查防火墙及权限。错误码 "+child.ExitCode);
   lastUndo=new UndoInfo{File=a.File,Mode=a.Mode,ExitOnFault=a.ExitOnFault,ExpiresAt=a.ExpiresAt};
   a.Mode=m;a.ExitOnFault=k;a.ExpiresAt=m==0?0:exp;expireAsked.Remove(a);bad=0;Save();UpdateList(a);Note(a.Name+" · "+a.Status+(exp!=0&&m!=0?" · "+ExpiryTextLong(exp):""));Result.Text="已保存。建议重新打开目标应用使连接重建。可点「撤销上一步」恢复。";
  }catch(Exception ex){Result.Text=ex.Message;}finally{IsEnabled=true;applying=false;}
 }
 async void Undo(object o,RoutedEventArgs e){
  var u=lastUndo;if(u==null)return;var a=items.FirstOrDefault(x=>x.File.Equals(u.File,StringComparison.OrdinalIgnoreCase));if(a==null){lastUndo=null;UndoBtn.IsEnabled=false;return;}
  string oldText=a.Mode==0?"跟随系统":(a.Mode==1?"限制直连":"阻止出站");string toText=u.Mode==0?"跟随系统":(u.Mode==1?"限制直连":"阻止出站");
  if(MessageBox.Show("撤销上一步：把「"+a.Name+"」从 "+oldText+" 恢复为 "+toText+"？","撤销上一步",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  try{
   var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--rule");p.ArgumentList.Add(u.File);p.ArgumentList.Add(u.Mode.ToString());
   using var child=Process.Start(p);await child.WaitForExitAsync();if(child.ExitCode!=0)throw new Exception("未能恢复规则，错误码 "+child.ExitCode);
   a.Mode=u.Mode;a.ExitOnFault=u.ExitOnFault;a.ExpiresAt=u.ExpiresAt;expireAsked.Remove(a);Save();UpdateList(a);lastUndo=null;UndoBtn.IsEnabled=false;Note(a.Name+" · 已撤销为 "+toText);Result.Text="已撤销。";
  }catch(Exception ex){Result.Text=ex.Message;}
 }
 void Log(object o,RoutedEventArgs e){
  var text=File.Exists(Core.Log)?string.Join(Environment.NewLine,File.ReadLines(Core.Log).TakeLast(200).Reverse()):"暂无活动";
  var w=new Window{Title="最近活动",Owner=this,Width=640,Height=440,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=(Brush)Resources["PanelBg"]};
  var dp=new DockPanel{Margin=new Thickness(14)};var bar=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,10)};var copy=new Button{Content="复制全部",Padding=new Thickness(10,5,10,5)};var open=new Button{Content="打开日志目录",Padding=new Thickness(10,5,10,5),Margin=new Thickness(8,0,0,0)};bar.Children.Add(copy);bar.Children.Add(open);DockPanel.SetDock(bar,Dock.Top);dp.Children.Add(bar);
  var box=new TextBox{IsReadOnly=true,Padding=new Thickness(12),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Text=text,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),FontSize=12};dp.Children.Add(box);
  copy.Click+=(_,_)=>{try{Clipboard.SetText(text);}catch{}};open.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+Core.Log+"\""){UseShellExecute=true});}catch{}};
  w.Content=dp;w.ShowDialog();
 }
 async void Refresh(object o,EventArgs e)=>await Check();
 async Task Check(){
 if(busy)return;busy=true;try{
  // 暂停记录只在恢复成功后清除（见 Resume）。自动恢复每次运行只请求一次管理员权限，没成就等用户点「恢复限制」或下次打开。
  if(Core.Settings.PauseUntil>0&&DateTime.Now.Ticks>=Core.Settings.PauseUntil&&!resumeAsked){resumeAsked=true;await Resume(false);}
  var expiring=items.Where(x=>x.Mode!=0&&Core.Expired(x.ExpiresAt)&&expireAsked.Add(x)).ToArray();
  foreach(var it in expiring){
   string error=null;
   try{var p=new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=true,Verb="runas"};p.ArgumentList.Add("--rule");p.ArgumentList.Add(it.File);p.ArgumentList.Add("0");using var ch=Process.Start(p);await ch.WaitForExitAsync();if(ch.ExitCode==0){it.Mode=0;it.ExitOnFault=false;it.ExpiresAt=0;expireAsked.Remove(it);Note(it.Name+" · 临时规则到期，已恢复跟随系统");}else error="错误码 "+ch.ExitCode;}catch(Exception ex){error=ex.Message;}
   if(error!=null){Note(it.Name+" · 临时规则到期，未能解除："+error);tray.ShowBalloonTip(4000,"渡口",it.Name+" 的临时规则已到期，但还没解除。请在渡口选「跟随系统」再点「应用规则」。",Forms.ToolTipIcon.Warning);}
  }
  if(expiring.Length>0){Save();UpdateList(Current);}
  var t=Task.Run(Core.Version);var region=await Task.Run(()=>Core.Region());var core=await t;SetChecks(region,core);bool ok=Core.RegionOk(region);lastCheck=DateTime.Now.ToString("HH:mm:ss");
  Health.Text=ok?"●  "+Core.ActiveName+"出口可达":"●  出口 · "+region;Health.Foreground=ok?Brushes.SeaGreen:Brushes.DarkOrange;Detail.Text=Core.ProxyAddress+"    ·    "+core;Foot.Text=$"{DateTime.Now:HH:mm:ss}   ·   {Core.Adapter()}   ·   允许 {Core.ActiveName} · {Core.ProxyAddress} · 每 {Core.Settings.IntervalSeconds} 秒";RefreshAudit();
  if(previous!=region){Note("代理出口 · "+region);previous=region;}
  bad=ok?0:bad+1;if(bad==2&&!applying){tray.ShowBalloonTip(4000,"渡口","连续两次未确认"+Core.ActiveName+"出口，请检查代理。",Forms.ToolTipIcon.Warning);
  foreach(var a in items.Where(x=>x.ExitOnFault&&x.Mode==1&&Core.Allowed(x.File)))foreach(var p in Process.GetProcessesByName(a.Name))using(p){try{if(string.Equals(p.MainModule.FileName,a.File,StringComparison.OrdinalIgnoreCase)&&p.MainWindowHandle!=IntPtr.Zero&&p.CloseMainWindow())Note("已请求正常退出 "+a.Name);}catch{Note("无法关闭 "+a.Name);}}}
 }finally{busy=false;}}
}
