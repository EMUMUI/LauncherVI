using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using LauncherVI.RuntimeRepair;

internal sealed class MemoryTransport : IArchiveTransport
{
    private readonly byte[] data; private readonly bool badTotal; internal bool Single; internal int Active, MaxActive;
    internal MemoryTransport(byte[] bytes, bool wrongTotal) { data=bytes; badTotal=wrongTotal; }
    public long Probe(string url) { return Single ? -1 : data.Length; }
    public RangeResult Download(string url,long? start,long? end,string path,long max,Action<long> progress)
    {
        int active=Interlocked.Increment(ref Active); int seen;
        do { seen=MaxActive; if(active<=seen) break; } while(Interlocked.CompareExchange(ref MaxActive,active,seen)!=seen);
        try
        {
            Thread.Sleep(80); int first=start.HasValue?(int)start.Value:0; int count=start.HasValue?(int)(end.Value-start.Value+1):data.Length;
            if(count>max) throw new InvalidDataException("fixture limit");
            using(FileStream f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { f.Write(data,first,count); }
            if(progress!=null) progress(count);
            return new RangeResult { Status=start.HasValue?206:200, Start=first, End=first+count-1, Total=badTotal?data.Length+1:data.Length, Bytes=count };
        }
        finally { Interlocked.Decrement(ref Active); }
    }
}

internal static class RuntimeRepairTests
{
    private static void Require(bool value,string message) { if(!value) throw new Exception(message); }
    private static string Sha(byte[] data,string algorithm) { using(HashAlgorithm h=algorithm=="SHA512"?(HashAlgorithm)SHA512.Create():SHA256.Create()) return BitConverter.ToString(h.ComputeHash(data)).Replace("-","").ToLowerInvariant(); }
    private static byte[] Package(Dictionary<string,byte[]> files)
    {
        using(MemoryStream m=new MemoryStream())
        {
            using(ZipArchive z=new ZipArchive(m,ZipArchiveMode.Create,true)) foreach(KeyValuePair<string,byte[]> p in files) { ZipArchiveEntry e=z.CreateEntry(p.Key); using(Stream s=e.Open()) s.Write(p.Value,0,p.Value.Length); }
            return m.ToArray();
        }
    }
    private static void RunCase(string root,string label,byte[] zip,Dictionary<string,byte[]> files,bool wrongTotal,bool wrongArchive,bool success)
    {
        string install=Path.Combine(root,label); Directory.CreateDirectory(install);
        string version="8.0.34"; StringBuilder manifest=new StringBuilder();
        foreach(KeyValuePair<string,byte[]> p in files) manifest.Append(Sha(p.Value,"SHA256")).Append("  ").Append(Path.GetFileName(p.Key)).Append("\n");
        File.WriteAllText(Path.Combine(install,"LauncherVI.runtime-files"),manifest.ToString(),Encoding.ASCII);
        string digest=Sha(zip,"SHA512"); if(wrongArchive) digest=new string('0',128);
        string json="{\"version\":\""+version+"\",\"url\":\"https://builds.dotnet.microsoft.com/fake.zip\",\"sha512\":\""+digest+"\"}";
        File.WriteAllText(Path.Combine(install,"LauncherVI.runtime-source.json"),json,new UTF8Encoding(false));
        string preserve=Path.Combine(install,"coreclr.dll");
        if(success) { Directory.CreateDirectory(Path.GetDirectoryName(preserve)); File.WriteAllText(preserve,"keep-existing"); }
        MemoryTransport transport=new MemoryTransport(zip,wrongTotal); transport.Single = label == "single"; List<string> progress=new List<string>();
        int code=new RepairEngine(transport,delegate(string text){lock(progress) progress.Add(text);}).Run(install);
        Require((code==0)==success,label+" return code mismatch: "+code);
        if(success)
        {
            Require(transport.MaxActive==(transport.Single ? 1 : 4),"unexpected number of active requests");
            Require(File.ReadAllText(preserve)=="keep-existing","existing file was overwritten");
            string host=Path.Combine(install,"hostfxr.dll"); Require(File.Exists(host),"missing flat install\\hostfxr.dll output");
            Require(!Directory.Exists(Path.Combine(install,"host")) && !Directory.Exists(Path.Combine(install,"shared")),"runtime was not installed flat at the root");
            Require(Sha(File.ReadAllBytes(host),"SHA256")==Sha(files["host/fxr/8.0.34/hostfxr.dll"],"SHA256"),"installed hostfxr content differs");
            Require(progress.Count>0,"progress was not reported");
        }
        else
        {
            Require(!File.Exists(preserve),"failure modified installation");
            Require(!Directory.Exists(Path.Combine(install,"host")),"failure left partial runtime files");
        }
        foreach(string dir in Directory.GetDirectories(install,".LauncherVI.RuntimeRepair-*")) throw new Exception("repair temp was not cleaned");
    }
    internal static int Main()
    {
        string root=Path.Combine(Path.GetDirectoryName(typeof(RuntimeRepairTests).Assembly.Location),"fixture-data-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            Dictionary<string,byte[]> files=new Dictionary<string,byte[]>();
            byte[] core=new byte[512*1024], fxr=new byte[384*1024]; new Random(14).NextBytes(core); new Random(28).NextBytes(fxr);
            files.Add("shared/Microsoft.NETCore.App/8.0.34/coreclr.dll",core); files.Add("host/fxr/8.0.34/hostfxr.dll",fxr);
            byte[] zip=Package(files);
            Dictionary<string,byte[]> names=new Dictionary<string,byte[]> { {"shared/Microsoft.NETCore.App/8.0.34/coreclr.dll",core},{"host/fxr/8.0.34/hostfxr.dll",fxr} };
            RunCase(root,"success",zip,names,false,false,true);
            RunCase(root,"single",zip,names,false,false,true);
            RunCase(root,"bad-total",zip,names,true,false,false);
            RunCase(root,"bad-digest",zip,names,false,true,false);
            Console.WriteLine("RuntimeRepair fixture: 4 cases passed."); return 0;
        }
        finally { try { Directory.Delete(root,true); } catch { } }
    }
}
