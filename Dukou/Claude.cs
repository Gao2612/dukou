using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
namespace Dukou;
public partial class Shell {
 string client;
 string ClientFile=>Path.Combine(Core.Root,"claude-path.txt");
 static bool ClientOK(string f)=>Core.Allowed(f)&&File.Exists(f)&&Path.GetFileName(f).Equals("Claude.exe",StringComparison.OrdinalIgnoreCase)&&!f.Contains(@"\.local\bin\",StringComparison.OrdinalIgnoreCase)&&!f.Contains(@"\claude-code\",StringComparison.OrdinalIgnoreCase);
 void Switch(bool special){
  RulesPage.Visibility=AddBtn.Visibility=RunBtn.Visibility=special?Visibility.Collapsed:Visibility.Visible;
  ClaudePage.Visibility=special?Visibility.Visible:Visibility.Collapsed;
  var active=new SolidColorBrush(Color.FromRgb(226,241,237));
  ClaudeTab.Background=special?active:Brushes.White;RulesTab.Background=special?Brushes.White:active;
 }
 void ToRules(object o,RoutedEventArgs e)=>Switch(false);
 void ToClaude(object o,RoutedEventArgs e){Switch(true);DetectClaude(null,null);}
 void DetectClaude(object o,RoutedEventArgs e){
  string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  var saved=File.Exists(ClientFile)?File.ReadAllText(ClientFile).Trim():"";
  client=new[]{saved,Path.Combine(local,@"AnthropicClaude\claude.exe"),Path.Combine(local,@"Programs\Claude\Claude.exe"),Path.Combine(local,@"Claude\Claude.exe")}.FirstOrDefault(ClientOK);
  if(client==null)client=Process.GetProcessesByName("Claude").Select(PathOf).FirstOrDefault(ClientOK);
  ClientName.Text=client??"没找到桌面版，请安装后选择程序";
  StartClaude.IsEnabled=ConfigureClaude.IsEnabled=client!=null;
  SandboxStatus.Text=File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Sandboxie-Plus\Start.exe"))?"检测到 Sandboxie Plus，本入口未使用沙箱。":"未启用沙箱 · 本机模式";
  if(Checks.Text=="")Checks.Text="等待检测";
  LaunchResult.Text="";
 }
 void LocateClaude(object o,RoutedEventArgs e){
  var d=new OpenFileDialog{InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),DereferenceLinks=false,Filter="Claude Desktop 或快捷方式|*.exe;*.lnk"};
  if(d.ShowDialog(this)!=true)return;
  try{var path=Core.Resolve(d.FileName);if(!ClientOK(path))throw new Exception("请选择 Claude Desktop 的 Claude.exe，不能选择命令行工具。");
  if(MessageBox.Show("请确认这是你安装的 Claude Desktop。\n"+path,"绑定本机应用",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  File.WriteAllText(ClientFile,path);DetectClaude(null,null);}
  catch(Exception ex){LaunchResult.Text=ex.Message;}
 }
 static bool SystemProxy(){
  try{using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");return (key?.GetValue("ProxyEnable") is int i&&i==1)&&ProxyMatches(key.GetValue("ProxyServer") as string);}catch{return false;}
 }
 static bool ProxyMatches(string server){
  if(string.IsNullOrWhiteSpace(server))return false;
  return server.Split(';',StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim().ToLowerInvariant()).Any(x=>{
   if(x.Contains("="))x=x.Split('=',2)[1].Trim();
   x=x.Replace("http://","").Replace("https://","").Replace("socks5://","").Replace("socks://","").Replace("[::1]","127.0.0.1");
   return x==Core.ProxyAddress||x=="127.0.0.1:"+Core.Settings.ProxyPort||x=="localhost:"+Core.Settings.ProxyPort;
  });
 }
 static bool Ready(string region,string core,bool proxy)=>Core.RegionOk(region)&&core.StartsWith("Mihomo v")&&proxy;
 void SetChecks(string region,string core){
  bool proxy=SystemProxy();
  Checks.Text="Clash　"+core+"\n系统代理　"+(proxy?Core.ProxyAddress:"未使用预期的 "+Core.Settings.ProxyPort+" 端口")+"\n代理出口　"+(Core.RegionOk(region)?Core.ActiveName:region)+"    ·    "+(Ready(region,core,proxy)?"启动前检查通过":"暂不启动");
 }
 void ClaudeRules(object o,RoutedEventArgs e){if(!ClientOK(client)){DetectClaude(null,null);return;}Switch(false);AddPath(client);}
 async void LaunchClaude(object o,RoutedEventArgs e){
  var f=client;if(!ClientOK(f)){DetectClaude(null,null);return;}
  if(items.Any(a=>a.File.Equals(f,StringComparison.OrdinalIgnoreCase)&&a.Mode==2)){LaunchResult.Text="这个应用当前已阻止出站。请先查看网络规则。";return;}
  if(Process.GetProcessesByName("Claude").Any(p=>f.Equals(PathOf(p),StringComparison.OrdinalIgnoreCase))){LaunchResult.Text="Claude 已在运行，未重复启动。";return;}
  StartClaude.IsEnabled=false;LaunchResult.Text="正在核对代理与出口…";
  try{
   var v=Task.Run(Core.Version);string r=await Task.Run(()=>Core.Region(true));var version=await v;SetChecks(r,version);
   if(f!=client||!ClientOK(f)||!Ready(r,version,SystemProxy())){LaunchResult.Text="未通过检查，Claude 没有启动。";return;}
   if(MessageBox.Show("仅完成启动前检查，未验证应用实际走哪条线路。继续打开？\n"+f,"打开 Claude Desktop",MessageBoxButton.YesNo,MessageBoxImage.Information,MessageBoxResult.No)!=MessageBoxResult.Yes){LaunchResult.Text="已取消启动。";return;}
   if(!SystemProxy()||f!=client||!ClientOK(f)){LaunchResult.Text="设置有变化，请重新检查。";return;}
   Process.Start(new ProcessStartInfo(f){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(f)});LaunchResult.Text="已请求 Windows 启动 Claude Desktop。";Note("Claude Desktop · 已请求启动");
  }catch(Exception ex){LaunchResult.Text=ex.Message;}finally{StartClaude.IsEnabled=ClientOK(client);}
 }
}
