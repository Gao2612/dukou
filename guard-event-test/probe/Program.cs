// Throwaway test harness, not app code.
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;
static class P {
 const string Remote="0.0.0.0-126.255.255.255,128.0.0.0-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff";
 const string Dir=@"C:\GuardTest";
 static string T(DateTime d)=>d.ToUniversalTime().ToString("HH:mm:ss.fff");
 static void Append(string f,string s){
  for(int i=0;i<100;i++)try{using var w=new FileStream(f,FileMode.Append,FileAccess.Write,FileShare.ReadWrite);w.Write(Encoding.UTF8.GetBytes(s+"\n"));return;}catch(IOException){Thread.Sleep(5);}
 }
 static int Main(string[] a){
  try{return a[0] switch{"guard"=>Guard(a.Length>1?a[1]:""),"connect"=>Connect(a[1],int.Parse(a[2]),int.Parse(a[3])),"hold"=>Hold(a[1],int.Parse(a[2]),int.Parse(a[3]),a[4]),_=>99};}
  catch(Exception e){Append(Dir+@"\error.log",T(DateTime.Now)+" "+string.Join(" ",a)+" "+e);return 98;}
 }
 // Reads the list from HKLM, writes back whatever is missing or changed.
 static int Guard(string tag){
  var started=Process.GetCurrentProcess().StartTime;var acts=new List<string>();
  dynamic policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true));
  dynamic rules=policy.Rules;
  using var k=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\DukouTest");
  foreach(var name in k?.GetValueNames()??[]){
   var file=(string)k.GetValue(name);
   dynamic r=null;try{r=rules.Item(name);}catch(FileNotFoundException){}
   if(r==null){
    r=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule",true));
    r.Name=name;r.ApplicationName=file;r.Direction=2;r.Protocol=256;r.RemoteAddresses=Remote;r.Action=0;r.Profiles=7;r.Enabled=true;
    rules.Add(r);acts.Add("add:"+name[^4..]);continue;
   }
   if(!(bool)r.Enabled||(int)r.Action!=0||!Same((string)r.RemoteAddresses)){
    if(!Same((string)r.RemoteAddresses))acts.Add("remote-was:"+(string)r.RemoteAddresses);
    r.RemoteAddresses=Remote;r.Action=0;r.Enabled=true;acts.Add("fix:"+name[^4..]);
   }
  }
  var p=Process.GetCurrentProcess();
  Append(Dir+@"\guard.log",$"{T(started)} {T(DateTime.Now)} cpu={p.TotalProcessorTime.TotalMilliseconds:0} wall={(DateTime.Now-started).TotalMilliseconds:0} mem={p.PeakWorkingSet64/1048576} user={Environment.UserName} {tag} [{string.Join(";",acts)}]");
  return 0;
 }
 static bool Same(string s)=>(s??"").Split(',').Select(x=>x.Trim().ToLowerInvariant()).ToHashSet().SetEquals(Remote.Split(','));
 static int Connect(string host,int port,int ms){
  using var s=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
  var ar=s.BeginConnect(host,port,null,null);
  if(!ar.AsyncWaitHandle.WaitOne(ms)){Console.WriteLine("timeout");return 2;}
  try{s.EndConnect(ar);Console.WriteLine("connected");return 0;}catch(SocketException e){Console.WriteLine("failed "+e.SocketErrorCode);return 1;}
 }
 // Retries until it gets a connection, then keeps using that one connection.
 static int Hold(string host,int port,int seconds,string log){
  var end=DateTime.Now.AddSeconds(seconds);TcpClient c=null;NetworkStream n=null;var buf=new byte[8192];int denied=0;
  while(DateTime.Now<end){
   if(n==null){
    try{c=new TcpClient(AddressFamily.InterNetwork);if(!c.ConnectAsync(host,port).Wait(1500))throw new Exception("timeout");n=c.GetStream();n.ReadTimeout=2000;n.WriteTimeout=2000;Append(log,T(DateTime.Now)+" OPEN after "+denied+" refused tries");}
    catch(Exception e){denied++;if(denied==1)Append(log,T(DateTime.Now)+" refused "+(e.GetBaseException() as SocketException)?.SocketErrorCode);c?.Dispose();n=null;Thread.Sleep(20);continue;}
   }
   try{n.Write(Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: "+host+"\r\nConnection: keep-alive\r\n\r\n"));int got=n.Read(buf);if(got==0)throw new Exception("closed by server");Append(log,T(DateTime.Now)+" reply "+got);}
   catch(Exception e){Append(log,T(DateTime.Now)+" LOST "+(e.GetBaseException() as SocketException)?.SocketErrorCode+" "+e.GetBaseException().Message);return 3;}
   Thread.Sleep(500);
  }
  Append(log,T(DateTime.Now)+" end, connection "+(n==null?"never opened":"still alive"));return 0;
 }
}
