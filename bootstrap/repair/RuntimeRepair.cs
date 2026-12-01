using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LauncherVI.RuntimeRepair
{
    internal sealed class SourceManifest { public string version { get; set; } public string url { get; set; } public string sha512 { get; set; } }
    internal sealed class RangeResult { public int Status; public long Start; public long End; public long Total; public long Bytes; }
    internal interface IArchiveTransport
    {
        long Probe(string url);
        RangeResult Download(string url, long? start, long? end, string path, long maxBytes, Action<long> progress);
    }

    internal sealed class HttpArchiveTransport : IArchiveTransport
    {
        private const int Retries = 3;
        private static readonly string[] Hosts = { "builds.dotnet.microsoft.com", "dotnetcli.azureedge.net", "dotnetcli.blob.core.windows.net", "download.visualstudio.microsoft.com" };
        private static Uri CheckedUri(string value)
        {
            Uri u;
            if (!Uri.TryCreate(value, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps || Array.IndexOf(Hosts, u.Host.ToLowerInvariant()) < 0) throw new InvalidDataException("Runtime URL is not on the approved Microsoft HTTPS host list.");
            ServicePoint point = ServicePointManager.FindServicePoint(u);
            if (point.ConnectionLimit < 4) point.ConnectionLimit = 4;
            return u;
        }
        private static HttpWebResponse Send(string url, long? start, long? end)
        {
            Uri current = CheckedUri(url);
            for (int redirect = 0; redirect <= 5; redirect++)
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(current);
                req.Method = "GET"; req.AllowAutoRedirect = false; req.Timeout = 30000; req.ReadWriteTimeout = 30000;
                req.Proxy = WebRequest.DefaultWebProxy;
                if (start.HasValue) req.AddRange(start.Value, end.Value);
                try { return (HttpWebResponse)req.GetResponse(); }
                catch (WebException ex)
                {
                    HttpWebResponse response = ex.Response as HttpWebResponse;
                    if (response == null) throw;
                    int code = (int)response.StatusCode;
                    if (code < 300 || code > 399) throw;
                    string location = response.Headers[HttpResponseHeader.Location]; response.Close();
                    if (String.IsNullOrEmpty(location) || redirect == 5) throw new WebException("Invalid or excessive runtime redirect.");
                    current = CheckedUri(new Uri(current, location).AbsoluteUri);
                }
            }
            throw new WebException("Runtime redirect limit exceeded.");
        }
        public long Probe(string url)
        {
            try
            {
                using (HttpWebResponse response = Send(url, 0, 0))
                {
                    int code = (int)response.StatusCode;
                    if (code == 200) return -1;
                    string cr = response.Headers["Content-Range"];
                    Match m = Regex.Match(cr ?? "", "^bytes 0-0/([0-9]+)$");
                    if (code != 206 || !m.Success || response.ContentLength != 1) throw new InvalidDataException("Malformed Range probe response.");
                    long length = Int64.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (length <= 0 || length > RepairEngine.MaxArchiveBytes) throw new InvalidDataException("Runtime archive exceeds the configured size limit.");
                    return length;
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null) response.Close();
                return -1;
            }
        }
        public RangeResult Download(string url, long? start, long? end, string path, long maxBytes, Action<long> progress)
        {
            Exception last = null;
            for (int attempt = 1; attempt <= Retries; attempt++)
            {
                try
                {
                    using (HttpWebResponse response = Send(url, start, end))
                    {
                        int code = (int)response.StatusCode;
                        long expected = start.HasValue ? end.Value - start.Value + 1 : -1;
                        long declaredTotal = -1;
                        if (start.HasValue)
                        {
                            Match m = Regex.Match(response.Headers["Content-Range"] ?? "", "^bytes ([0-9]+)-([0-9]+)/([0-9]+)$");
                            if (code != 206 || !m.Success || Int64.Parse(m.Groups[1].Value) != start.Value || Int64.Parse(m.Groups[2].Value) != end.Value) throw new InvalidDataException("Invalid range response.");
                            declaredTotal = Int64.Parse(m.Groups[3].Value);
                            if (response.ContentLength != expected) throw new InvalidDataException("Range Content-Length mismatch.");
                        }
                        else if (code != 200) throw new InvalidDataException("Expected HTTP 200 for full download.");
                        if (response.ContentLength > maxBytes || (start.HasValue && (declaredTotal > maxBytes || declaredTotal <= end.Value))) throw new InvalidDataException("Runtime archive exceeds the configured size limit.");
                        long count = 0;
                        using (Stream input = response.GetResponseStream())
                        using (FileStream output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buffer = new byte[65536]; int n;
                            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                count += n;
                                if (count > maxBytes || (start.HasValue && count > expected)) throw new InvalidDataException("Runtime response exceeded its byte limit.");
                                output.Write(buffer, 0, n); if (progress != null) progress(n);
                            }
                        }
                        if (response.ContentLength >= 0 && count != response.ContentLength) throw new InvalidDataException("Response body length mismatch.");
                        if (start.HasValue && count != expected) throw new InvalidDataException("Range body length mismatch.");
                        return new RangeResult { Status = code, Start = start ?? 0, End = end ?? (count - 1), Total = declaredTotal, Bytes = count };
                    }
                }
                catch (Exception ex)
                {
                    if (ex is OperationCanceledException) throw;
                    last = ex; try { if (File.Exists(path)) File.Delete(path); } catch { }
                    if (attempt < Retries) Thread.Sleep(200 * attempt);
                }
            }
            throw last ?? new WebException("Download failed.");
        }
    }

    internal sealed class RepairEngine
    {
        internal const long MaxArchiveBytes = 536870912;
        private readonly IArchiveTransport transport;
        private readonly Action<string> progress;
        internal RepairEngine(IArchiveTransport value, Action<string> reporter) { transport = value; progress = reporter; }
        private static volatile bool cancelled;
        private static void CheckCancelled() { if (cancelled) throw new OperationCanceledException(); }
        private void Report(string text) { CheckCancelled(); if (progress != null) progress(text); else { Console.Write("\r" + text.PadRight(100)); } }
        private static string Hash(string path, string algorithm)
        {
            using (HashAlgorithm h = algorithm == "SHA512" ? (HashAlgorithm)SHA512.Create() : SHA256.Create())
            using (FileStream s = File.OpenRead(path)) return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }
        private static bool Reparse(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        internal static string ValidateInstallPath(string input)
        {
            if (String.IsNullOrWhiteSpace(input) || !Path.IsPathRooted(input)) throw new ArgumentException("Install directory must be an absolute path.");
            string full = Path.GetFullPath(input); string root = Path.GetPathRoot(full); string cursor = root;
            if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Install directory does not exist.");
            string rest = full.Substring(root.Length);
            foreach (string part in rest.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (part.Length == 0) continue; cursor = Path.Combine(cursor, part);
                if (Directory.Exists(cursor) && Reparse(cursor)) throw new IOException("Install path contains a reparse point: " + cursor);
            }
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        private static Dictionary<string,string> ReadFiles(string path)
        {
            Dictionary<string,string> result = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (string line in File.ReadAllLines(path, Encoding.ASCII))
            {
                Match m = Regex.Match(line, "^([0-9a-fA-F]{64})  ([A-Za-z0-9][A-Za-z0-9._+-]*)$");
                if (!m.Success || result.ContainsKey(m.Groups[2].Value)) throw new InvalidDataException("Invalid or duplicate runtime file manifest entry.");
                result.Add(m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant());
            }
            if (result.Count == 0) throw new InvalidDataException("Runtime file manifest is empty."); return result;
        }
        private static string EnsureTarget(string root, string relative)
        {
            string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Target path escapes install directory.");
            string cursor = root; string[] parts = relative.Split('/');
            for (int i=0;i<parts.Length;i++)
            {
                cursor = Path.Combine(cursor, parts[i]);
                if (Directory.Exists(cursor) || File.Exists(cursor))
                {
                    if (Reparse(cursor)) throw new IOException("Reparse point in runtime target path.");
                    if (i < parts.Length-1 && !Directory.Exists(cursor)) throw new IOException("Runtime target parent is not a directory.");
                }
            }
            return full;
        }
        private static void SafeCleanup(string root, string temp)
        {
            if (!temp.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(temp)) return;
            if (Reparse(temp)) return;
            foreach (string entry in Directory.GetFileSystemEntries(temp))
            {
                if (Reparse(entry)) continue;
                if (Directory.Exists(entry)) SafeCleanup(temp, entry); else File.Delete(entry);
            }
            Directory.Delete(temp, false);
        }
        private string DownloadArchive(string url, string temp)
        {
            long size = transport.Probe(url); string archive = Path.Combine(temp, "runtime.zip");
            if (size > MaxArchiveBytes) throw new InvalidDataException("Runtime archive exceeds 512 MiB.");
            if (size <= 0)
            {
                long got = 0; Report("Downloading runtime archive (single stream)...");
                RangeResult full = transport.Download(url, null, null, archive, MaxArchiveBytes, delegate(long n) { Interlocked.Add(ref got,n); Report("Downloading runtime archive: " + got.ToString("N0") + " bytes"); });
                if (full.Bytes <= 0 || full.Bytes > MaxArchiveBytes) throw new InvalidDataException("Invalid full download size."); return archive;
            }
            int workers = 4; long chunk = (size + workers - 1) / workers;
            string[] partPaths = new string[workers]; Task<RangeResult>[] tasks = new Task<RangeResult>[workers];
            long completed = 0;
            for (int i=0;i<workers;i++)
            {
                long start = i * chunk; if (start >= size) { tasks[i] = null; continue; }
                long end = Math.Min(size - 1, start + chunk - 1); partPaths[i] = Path.Combine(temp, "range-" + i + ".bin"); long s = start, e = end; string partPath = partPaths[i];
                tasks[i] = Task.Factory.StartNew(delegate { return transport.Download(url, s, e, partPath, MaxArchiveBytes, delegate(long n) { long total = Interlocked.Add(ref completed,n); Report("Downloading runtime archive: " + total.ToString("N0") + " / " + size.ToString("N0") + " bytes"); }); });
            }
            try
            {
                for (int i=0;i<workers;i++) if (tasks[i] != null)
                {
                    RangeResult r = tasks[i].Result; long expectedEnd = Math.Min(size-1, i*chunk+chunk-1);
                    if (r.Status != 206 || r.Start != i*chunk || r.End != expectedEnd || r.Total != size || r.Bytes != r.End-r.Start+1) throw new InvalidDataException("Range response did not match the probed archive size.");
                }
            }
            catch { for(int i=0;i<workers;i++) if(tasks[i]!=null) try { tasks[i].Wait(); } catch { } throw; }
            using (FileStream output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                for(int i=0;i<workers;i++) if(partPaths[i]!=null) using(FileStream input=File.OpenRead(partPaths[i])) input.CopyTo(output);
            if(new FileInfo(archive).Length!=size) throw new InvalidDataException("Assembled archive length mismatch."); return archive;
        }
        internal int Run(string install)
        {
            string temp = null; List<string> created = new List<string>();
            try
            {
                install = ValidateInstallPath(install);
                string sourcePath = Path.Combine(install,"LauncherVI.runtime-source.json"); string filesPath = Path.Combine(install,"LauncherVI.runtime-files");
                if (!File.Exists(sourcePath) || !File.Exists(filesPath)) throw new FileNotFoundException("Runtime source and files manifests must be beside the installed launcher.");
                if ((File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0 || (File.GetAttributes(filesPath) & FileAttributes.ReparsePoint) != 0) throw new IOException("Runtime manifests cannot be reparse points.");
                SourceManifest source = new JavaScriptSerializer { MaxJsonLength = 65536 }.Deserialize<SourceManifest>(File.ReadAllText(sourcePath, Encoding.UTF8));
                if(source==null || String.IsNullOrEmpty(source.version) || !Regex.IsMatch(source.version,"^[0-9]+\\.[0-9]+\\.[0-9]+(?:[-+][A-Za-z0-9.-]+)?$") || !Regex.IsMatch(source.sha512??"","^[0-9a-fA-F]{128}$")) throw new InvalidDataException("Invalid runtime source manifest.");
                Uri uri; if(!Uri.TryCreate(source.url,UriKind.Absolute,out uri) || uri.Scheme!="https" || Array.IndexOf(new[]{"builds.dotnet.microsoft.com","dotnetcli.azureedge.net","dotnetcli.blob.core.windows.net","download.visualstudio.microsoft.com"},uri.Host.ToLowerInvariant())<0) throw new InvalidDataException("Runtime URL is not approved.");
                Dictionary<string,string> expected=ReadFiles(filesPath);
                temp=Path.Combine(install,".LauncherVI.RuntimeRepair-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
                if(Reparse(temp)) throw new IOException("Repair temp directory is a reparse point.");
                string archive=DownloadArchive(source.url,temp);
                Report("Verifying runtime archive SHA-512..."); if(Hash(archive,"SHA512")!=source.sha512.ToLowerInvariant()) throw new InvalidDataException("Runtime archive SHA-512 mismatch.");
                Dictionary<string,ZipArchiveEntry> entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);
                using(ZipArchive zip=ZipFile.OpenRead(archive))
                {
                    foreach(ZipArchiveEntry e in zip.Entries)
                    {
                        string prefix="shared/Microsoft.NETCore.App/"+source.version+"/"; string fxr="host/fxr/"+source.version+"/"; string name=null;
                        if(e.FullName.StartsWith(prefix,StringComparison.Ordinal) && e.FullName.IndexOf('/',prefix.Length)<0) name=e.FullName.Substring(prefix.Length);
                        else if(e.FullName.StartsWith(fxr,StringComparison.Ordinal) && e.FullName.IndexOf('/',fxr.Length)<0) name=e.FullName.Substring(fxr.Length);
                        if(name!=null && expected.ContainsKey(name)) { if(entries.ContainsKey(name)) throw new InvalidDataException("Duplicate runtime archive filename: "+name); entries.Add(name,e); }
                    }
                    List<Tuple<string,string>> staged=new List<Tuple<string,string>>();
                    foreach(KeyValuePair<string,string> item in expected)
                    {
                        ZipArchiveEntry entry; if(!entries.TryGetValue(item.Key,out entry)) continue;
                        string relative=item.Key;
                        string stage=Path.Combine(temp,"stage-"+Guid.NewGuid().ToString("N")); using(Stream input=entry.Open()) using(FileStream output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)) input.CopyTo(output);
                        if(Hash(stage,"SHA256")!=item.Value) throw new InvalidDataException("Runtime file SHA-256 mismatch: "+item.Key); staged.Add(Tuple.Create(relative,stage));
                    }
                    foreach(KeyValuePair<string,string> item in expected) if(!entries.ContainsKey(item.Key))
                    {
                        string destination=Path.Combine(install,item.Key);
                        if(!File.Exists(destination)) throw new InvalidDataException("Runtime file missing from archive and installation: "+item.Key);
                    }
                    List<Tuple<string,string,string>> commits=new List<Tuple<string,string,string>>();
                    foreach(Tuple<string,string> pair in staged) { string dest=EnsureTarget(install,pair.Item1); if(!File.Exists(dest)) commits.Add(Tuple.Create(pair.Item1,pair.Item2,dest)); }
                    Report("Installing verified runtime files...");
                    foreach(Tuple<string,string,string> c in commits)
                    {
                        CheckCancelled();
                        string parent=Path.GetDirectoryName(c.Item3); EnsureTarget(install,c.Item1);
                        if(!Directory.Exists(parent)) Directory.CreateDirectory(parent); EnsureTarget(install,c.Item1);
                        if(File.Exists(c.Item3)) continue; File.Move(c.Item2,c.Item3); created.Add(c.Item3);
                    }
                    Report("Runtime repair complete."); return 0;
                }
            }
            catch(Exception ex)
            {
                foreach(string path in created) try { if(File.Exists(path)) File.Delete(path); } catch { }
                Console.Error.WriteLine("Runtime repair failed: "+ex.Message); return 1;
            }
            finally { if(temp!=null) try { SafeCleanup(install,temp); } catch(Exception ex) { Console.Error.WriteLine("Temporary repair data cleanup failed: "+ex.Message); } Console.WriteLine(); }
        }
#if !RUNTIME_REPAIR_TEST
        internal static int Main(string[] args)
        {
            // .NET Framework 4.x defaults may omit TLS 1.2 on older Windows configurations.
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            if(args==null || args.Length!=2 || args[0]!="--install-dir") { Console.Error.WriteLine("Usage: LauncherVI.RuntimeRepair.exe --install-dir <absolute-directory>"); return 2; }
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; cancelled = true; };
            return new RepairEngine(new HttpArchiveTransport(),null).Run(args[1]);
        }
#endif
    }
}
