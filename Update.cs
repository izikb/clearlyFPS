using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace clearlyFPS {
internal sealed class UpdateStore {
    const string Feed="https://github.com/izikb/clearlyFPS/releases/latest/download/";
    const int MaxBody=8*1024*1024,MaxHeader=2048;
    public static Version Current=>typeof(UpdateStore).Assembly.GetName().Version;
    readonly string root,publicKey;
    readonly Func<string,int,CancellationToken,Task<byte[]>> read;
    public UpdateStore():this(Path.Combine(Capture.Home,"Updates"),Key(),Fetch){}
    internal UpdateStore(string path,string key,Func<string,int,CancellationToken,Task<byte[]>> download) {
        root=path;publicKey=key;read=download;
    }
    static string Key() {
        using(var stream=typeof(UpdateStore).Assembly.GetManifestResourceStream("Publisher.xml"))
        using(var reader=new StreamReader(stream))return reader.ReadToEnd().Trim();
    }
    static async Task<byte[]> Fetch(string name,int limit,CancellationToken cancel) {
        // This portable executable has no app.config. Use Windows TLS defaults
        // even when the Framework would infer legacy settings for the host.
        System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.SystemDefault;
        using(var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
        using(var client=new HttpClient(handler))
        using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var token=timeout.Token;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("clearlyFPS/"+Current.ToString(3));
            Uri uri=new Uri(Feed+name);
            for(int hop=0;hop<5;hop++) {
                if(uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo!="" ||
                   (uri.Host!="github.com" && !uri.Host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Unexpected update location.");
                using(var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false)) {
                    if((int)response.StatusCode>=300 && (int)response.StatusCode<400 && response.Headers.Location!=null) {
                        uri=new Uri(uri,response.Headers.Location);continue;
                    }
                    if(!response.IsSuccessStatusCode)throw new IOException("Release feed unavailable.");
                    if(response.Content.Headers.ContentLength>limit)throw new InvalidDataException("Package size exceeds limit.");
                    using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(var bytes=new MemoryStream()) {
                        var buffer=new byte[16384];
                        int count;
                        while((count=await stream.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))>0) {
                            if(bytes.Length+count>limit)throw new InvalidDataException("Package size exceeds limit.");
                            bytes.Write(buffer,0,count);
                        }
                        return bytes.ToArray();
                    }
                }
            }
        }
        throw new IOException("Unexpected release redirect.");
    }
    internal sealed class Offer {
        public Version Version;
        public int Size;
        public string Hash;
        public byte[] Header;
        public void Check(byte[] bytes) {
            using(var sha=SHA256.Create())
                if(bytes.Length!=Size || Hash!=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-",""))
                    throw new InvalidDataException("Update checksum mismatch.");
        }
    }
    internal Offer Verify(byte[] header) {
        if(header.Length>MaxHeader)throw new InvalidDataException();
        var lines=Encoding.ASCII.GetString(header).Split('\n');
        if(lines.Length!=2)throw new InvalidDataException("Incomplete update information.");
        using(var rsa=new RSACryptoServiceProvider()) {
            rsa.PersistKeyInCsp=false;
            rsa.FromXmlString(publicKey);
            if(!rsa.VerifyData(Encoding.ASCII.GetBytes(lines[0]),Convert.FromBase64String(lines[1]),
                    HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("Unrecognized update signature.");
        }
        var parts=lines[0].Split('|');
        if(parts.Length!=4 || parts[0]!="clearlyFPS/1" || !Version.TryParse(parts[1],out var version) ||
           version.Revision!=0 || !int.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out int size) ||
           size<=0 || size>MaxBody || parts[3].Length!=64)throw new InvalidDataException("Unsupported update.");
        return new Offer{Header=header,Version=version,Size=size,Hash=parts[3]};
    }
    public async Task<Offer> CheckAsync(CancellationToken cancel) {
        var header=await read("clearlyFPS.manifest",MaxHeader,cancel).ConfigureAwait(false);
        var offer=Verify(header);
        return offer.Version>Current && offer.Version>InstalledVersion()?offer:null;
    }
    public async Task InstallAsync(Offer offer,CancellationToken cancel) {
        var trusted=Verify(offer.Header);
        if(trusted.Version<=Current || trusted.Version<=InstalledVersion())throw new InvalidDataException("Already installed.");
        var body=await read("clearlyFPS.Core.dll",trusted.Size,cancel).ConfigureAwait(false);
        trusted.Check(body);
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        string temp=Path.Combine(root,Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var w=new BinaryWriter(stream)) {
                w.Write(trusted.Header.Length);w.Write(trusted.Header);w.Write(body);stream.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            string active=Path.Combine(root,"active.cfp");
            if(File.Exists(active))File.Replace(temp,active,Path.Combine(root,"previous.cfp"));
            else File.Move(temp,active);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
    Version InstalledVersion() {
        var installed=Load(false,out _);
        return installed??Current;
    }
    internal Version Load(bool run,out MethodInfo entry) {
        entry=null;
        foreach(var name in new[]{"active.cfp","previous.cfp"}) {
            string path=Path.Combine(root,name);
            if(!File.Exists(path))continue;
            try {
                using(var stream=File.OpenRead(path))
                using(var reader=new BinaryReader(stream)) {
                    int size=reader.ReadInt32();
                    if(size<=0 || size>MaxHeader)continue;
                    var offer=Verify(reader.ReadBytes(size));
                    if(offer.Version<=Current || stream.Length-stream.Position!=offer.Size)continue;
                    var bytes=reader.ReadBytes(offer.Size);
                    offer.Check(bytes);
                    if(run) {
                        var core=Assembly.Load(bytes);
                        if(core.GetName().Name!="clearlyFPS.Core" || core.GetName().Version!=offer.Version)continue;
                        entry=core.GetType("clearlyFPS.Program",true).GetMethod("RunApp",BindingFlags.Static|BindingFlags.Public,
                            null,new[]{typeof(string[])},null);
                        if(entry==null)continue;
                    }
                    return offer.Version;
                }
            } catch(Exception) { /* An invalid local package never blocks the bundled app. */ }
        }
        return null;
    }
    internal static MethodInfo InstalledEntry() {
        var store=new UpdateStore();
        store.Load(true,out var entry);
        return entry;
    }
}
}
