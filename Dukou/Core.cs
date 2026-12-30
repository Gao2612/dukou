using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Pipes;
namespace Dukou;
public class Settings {
 public string[] ExpectedRegions{get;set;}=new[]{"SG","JP","HK","TW","US","KR"};
 public string ActiveRegion{get;set;}="SG";
 public string ProxyHost{get;set;}="127.0.0.1";
 public int ProxyPort{get;set;}=7897;
 public long PauseUntil{get;set;}=0;
 public int IntervalSeconds{get;set;}=30;
 public int LogMaxBytes{get;set;}=256000;
}
public class RuleInfo {
 public string Name{get;set;}
 public string ApplicationName{get;set;}
 public string Remote{get;set;}
 public bool Enabled{get;set;}
 public int Action{get;set;}
}
static class Core {
 public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Dukou");
 public static string Store=>Path.Combine(Root,"rules.json");
 public static string Log=>Path.Combine(Root,"activity.log");
 public static string SettingsFile=>Path.Combine(Root,"settings.json");
 public static Settings Settings{get;private set;}=LoadSettings();
 // 开机时刻（本地时间）。只在启动时算一次：每次重算都会差几毫秒到几秒，而本进程运行期间不可能跨过重启。
 // .NET 11 起 TickCount64 不再计入睡眠时间，升级目标框架前要先换掉它。
 public static readonly long Boot=DateTime.Now.Ticks-Environment.TickCount64*TimeSpan.TicksPerMillisecond;
 public static bool SameBoot(long saved,long boot)=>Math.Abs(boot-saved)<=TimeSpan.TicksPerMinute;
 public static bool Expired(long e){if(e==0)return false;if(e>0)return DateTime.Now.Ticks>=e;return !SameBoot(-e,Boot);}
 static string[] CleanRegions(string[] raw){
  return (raw??new string[0]).Select(x=>(x??"").Trim().ToUpperInvariant()).Where(x=>x.Length==2&&x.All(c=>c>='A'&&c<='Z')).Distinct().ToArray();
 }
 static Settings LoadSettings(){
  var s=new Settings();
  try{
   if(File.Exists(SettingsFile)){
    var d=JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile),new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
    if(d!=null){
     var regions=CleanRegions(d.ExpectedRegions);
     if(regions.Length>0)s.ExpectedRegions=regions;
     var active=(d.ActiveRegion??"").Trim().ToUpperInvariant();
     if(active.Length==2&&s.ExpectedRegions.Contains(active))s.ActiveRegion=active;
     if(!s.ExpectedRegions.Contains(s.ActiveRegion))s.ActiveRegion=s.ExpectedRegions[0];
     if(!string.IsNullOrWhiteSpace(d.ProxyHost))s.ProxyHost=d.ProxyHost.Trim();
     if(d.ProxyPort>0&&d.ProxyPort<65536)s.ProxyPort=d.ProxyPort;
     if(d.IntervalSeconds>=5&&d.IntervalSeconds<=3600)s.IntervalSeconds=d.IntervalSeconds;
     if(d.LogMaxBytes>=1024)s.LogMaxBytes=d.LogMaxBytes;
     if(d.PauseUntil>0&&d.PauseUntil<=DateTime.MaxValue.Ticks)s.PauseUntil=d.PauseUntil;
    }
   }
  }catch{}
  if(!s.ExpectedRegions.Contains(s.ActiveRegion))s.ActiveRegion=s.ExpectedRegions[0];
  return s;
 }
 public static void SaveSettings(){
  try{Directory.CreateDirectory(Root);File.WriteAllText(SettingsFile,JsonSerializer.Serialize(Settings,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));}catch{}
 }
 public static void SetActiveRegion(string code){
  code=(code??"").Trim().ToUpperInvariant();
  if(Settings.ExpectedRegions.Contains(code)&&code!=Settings.ActiveRegion){Settings.ActiveRegion=code;SaveSettings();}
 }
 public static string ProxyAddress=>Settings.ProxyHost+":"+Settings.ProxyPort;
 public static string ProxyUrl=>"http://"+ProxyAddress;
 public static string ActiveName=>RegionName(Settings.ActiveRegion);
 public static string CandidateNames=>string.Join(" / ",Settings.ExpectedRegions.Select(RegionName));
 public static string RegionName(string code)=>code switch{"SG"=>"新加坡","JP"=>"日本","HK"=>"香港","TW"=>"台湾","US"=>"美国","KR"=>"韩国","GB"=>"英国","DE"=>"德国","FR"=>"法国","CA"=>"加拿大","AU"=>"澳大利亚","NL"=>"荷兰","RU"=>"俄罗斯",_=>code};
 public static bool RegionOk(string region){
  if(string.IsNullOrEmpty(region)||region=="无法确认")return false;
  var codes=region.Split(new[]{" / "},StringSplitOptions.RemoveEmptyEntries);
  return codes.Length>0&&codes.All(c=>string.Equals(c,Settings.ActiveRegion,StringComparison.OrdinalIgnoreCase));
 }
 public static string Key(string file)=>"Dukou-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())))[..24];
 public static bool Allowed(string f)=>!string.IsNullOrEmpty(f)&&Path.IsPathFullyQualified(f)&&!f.StartsWith(@"\\")&&f.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&!f.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+@"\",StringComparison.OrdinalIgnoreCase)&&!new[]{"dukou","mihomo","verge-mihomo","clash-verge","clash-verge-service","powershell","pwsh","cmd","rundll32","explorer","wscript","cscript","mshta","svchost","services","lsass","wininit","winlogon","csrss"}.Contains(Path.GetFileNameWithoutExtension(f).ToLowerInvariant());
 public static string Resolve(string file){
  if(file.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)){
   dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
   dynamic link=shell.CreateShortcut(file);
   file=Environment.ExpandEnvironmentVariables((string)link.TargetPath);
   if(!string.IsNullOrWhiteSpace((string)link.Arguments)){
    var launcher=Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
    if(new[]{"chrome","msedge","firefox","brave","opera","msedge_proxy","chrome_proxy","update","java","javaw","python","pythonw","node","dotnet","steam","launcher"}.Contains(launcher)||((string)link.Arguments).Contains("://"))throw new Exception("此快捷方式通过浏览器或通用启动器打开。请从运行中选择真实程序。");
   }
  }
  if(!Allowed(file)||!File.Exists(file))throw new Exception("需要本机 EXE 或指向它的快捷方式。系统组件、网页和代理核心不可选。");
  return Path.GetFullPath(file);
 }
 public static int Set(string file,int mode,bool dry=false){
  file=Path.GetFullPath(file);
  if((!dry&&!Allowed(file))||mode<0||mode>2||(mode>0&&!File.Exists(file)))return 2;
  string key=Key(file);
  return Write(Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true)),()=>Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule",true)),key,file,mode,dry);
 }
 // 已有规则也要逐项写回：只改 RemoteAddresses 的话，被停用或改成"允许"的规则永远修不好。
 public static int Write(dynamic policy,Func<object> create,string key,string file,int mode,bool dry){
  dynamic rules=policy.Rules;
  dynamic old=null;
  foreach(dynamic entry in rules)if(entry.Name==key){old=entry;break;}
  if(old!=null&&!string.Equals((string)old.ApplicationName,file,StringComparison.OrdinalIgnoreCase))return 3;
  if(mode==0){if(old!=null)rules.Remove(key);return 0;}
  foreach(int i in new[]{1,2,4})if(!(bool)policy.FirewallEnabled[i])return 4;
  // 方向或协议被改过时不在原规则上改（防火墙逐项校验，可能拒绝），备好新规则后替换。
  bool replace=old!=null&&((int)old.Direction!=2||(int)old.Protocol!=256);
  bool fresh=dry||old==null||replace;
  dynamic rule=fresh?create():old;
  if(fresh){rule.Name=key;rule.ApplicationName=file;rule.Direction=2;rule.Protocol=256;}
  rule.RemoteAddresses=mode==2?"*":"0.0.0.0-126.255.255.255,128.0.0.0-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff";
  rule.Action=0;rule.Profiles=7;rule.Enabled=true;
  if(dry)return string.IsNullOrEmpty((string)rule.RemoteAddresses)?6:0;
  if(replace)rules.Remove(key);
  if(fresh)rules.Add(rule);
  dynamic check=rules.Item(key);
  return check.Enabled&&check.Direction==2&&check.Action==0?0:5;
 }
 public static RuleInfo[] ReadRules(){
  try{
   dynamic policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true));
   var list=new List<RuleInfo>();
   foreach(dynamic r in policy.Rules){
    string n=(string)r.Name;
    if(!n.StartsWith("Dukou-",StringComparison.Ordinal))continue;
    list.Add(new RuleInfo{Name=n,ApplicationName=(string)r.ApplicationName,Remote=(string)r.RemoteAddresses,Enabled=(bool)r.Enabled,Action=(int)r.Action});
   }
   return list.ToArray();
  }catch{return null;}
 }
 public static int RemoveAllRules(){
  try{
   dynamic policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true));
   var names=new List<string>();
   foreach(dynamic r in policy.Rules){string n=(string)r.Name;if(n.StartsWith("Dukou-",StringComparison.Ordinal))names.Add(n);}
   foreach(var n in names)policy.Rules.Remove(n);
   return 0;
  }catch{return 12;}
 }
 public static int RestoreAllRules(){
  try{
   if(!File.Exists(Store))return 0;
   var list=JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(Store))??new();
   int failed=0;
   foreach(var it in list)if(it.Mode>0&&File.Exists(it.File)){try{if(Set(it.File,it.Mode)!=0)failed++;}catch{failed++;}}
   return failed==0?0:13;
  }catch{return 14;}
 }
 public static async Task<string> Version(){
  var candidates=Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName).Where(n=>n.StartsWith("verge-mihomo-",StringComparison.Ordinal)||n.StartsWith("mihomo-",StringComparison.Ordinal)).ToArray();
  foreach(var name in candidates){
   try{
    using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
    using var c=new CancellationTokenSource(1500);await pipe.ConnectAsync(c.Token);
    await pipe.WriteAsync(Encoding.ASCII.GetBytes("GET /version HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n"),c.Token);
    using var reader=new StreamReader(pipe);var data=await reader.ReadToEndAsync(c.Token);
    using var doc=JsonDocument.Parse(data.Split("\r\n\r\n",2)[1]);return "Mihomo "+doc.RootElement.GetProperty("version").GetString();
   }catch{}
  }
  return "控制接口不可用";
 }
 public static async Task<string> Region(bool fresh=false){
  using var h=new HttpClientHandler{Proxy=new WebProxy(ProxyUrl),UseProxy=true,AllowAutoRedirect=false};
  using var http=new HttpClient(h){Timeout=TimeSpan.FromSeconds(6)};
  async Task<string> Get(string url){try{return (await http.GetStringAsync(url)).Trim();}catch{return "";}}
  var trace=(await Get("https://www.cloudflare.com/cdn-cgi/trace")).Split('\n');
  string Field(string name)=>trace.FirstOrDefault(x=>x.StartsWith(name,StringComparison.Ordinal))?[name.Length..].Trim()??"";
  string ip=Field("ip="),cloudflare=Code(Field("loc="));
  // ipinfo 免登录每个出口 IP 每天约 1000 次，30 秒一查会用完；出口 IP 没变时沿用 5 分钟内的结果。
  var last=lastIpinfo;
  if(!fresh&&last!=null&&ip!=""&&last.Ip==ip&&Environment.TickCount64-last.At<300000)return JoinRegions(last.Code,cloudflare);
  string ipinfo=Code(await Get("https://ipinfo.io/country"));
  lastIpinfo=ip!=""&&ipinfo!=""?new IpinfoHit(ip,ipinfo,Environment.TickCount64):null;
  return JoinRegions(ipinfo,cloudflare);
 }
 record IpinfoHit(string Ip,string Code,long At);
 static IpinfoHit lastIpinfo;
 static string Code(string s)=>System.Text.RegularExpressions.Regex.IsMatch(s,"^[A-Z]{2}$")?s:"";
 // 两个来源都要有结果。只有一个有结果时带上说明返回，RegionOk() 因此不会通过。
 public static string JoinRegions(string ipinfo,string cloudflare){
  if(ipinfo==""&&cloudflare=="")return "无法确认";
  if(ipinfo=="")return cloudflare+" / ipinfo 无结果";
  if(cloudflare=="")return ipinfo+" / Cloudflare 无结果";
  return ipinfo==cloudflare?ipinfo:ipinfo+" / "+cloudflare;
 }
 public static string Adapter(){
  try{return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.OperationalStatus==OperationalStatus.Up&&(n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211||n.NetworkInterfaceType==NetworkInterfaceType.Ethernet)&&n.GetIPProperties().GatewayAddresses.Count>0)?.Name??"未检测到网关";}catch{return "网卡未知";}
 }
}
