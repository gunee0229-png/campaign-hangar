using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

// Human-readable metadata for developer and release builds. This does not
// replace a trusted publisher certificate or certify an antivirus result.
[assembly: System.Reflection.AssemblyTitle("Campaign Hangar")]
#if RECOVERY_WORKER
[assembly: System.Reflection.AssemblyDescription("StarCraft II custom campaign manager; "+CampaignHangar.AppUninstall.RecoveryOwnedWorkerProtocol)]
#else
[assembly: System.Reflection.AssemblyDescription("StarCraft II custom campaign manager")]
#endif
[assembly: System.Reflection.AssemblyCompany("Campaign Hangar Project")]

[assembly: System.Reflection.AssemblyVersion("1.1.2.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.2.0")]
[assembly: System.Reflection.AssemblyProduct("CampaignHangar.release")]

namespace CampaignHangar
{
    // Shared by the normal application, setup and updater. Installation and
    // removal have their own explicitly scoped maintenance entry points.
    internal static class AppPrivilegePolicy
    {
        internal const int AccessDenied=5, UnsupportedArgument=2;
        internal const string StandardUserNotice="일반 사용자 권한으로 격납고를 열지 못했습니다. 파일 속성의 호환성 탭에서 관리자 권한 실행 설정을 확인하거나 PC 관리자에게 문의해 주세요.";
        const string Relaunched="--hangar-standard-session";
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct Group {internal IntPtr sid; internal uint attributes;}
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct Child {internal IntPtr process,thread;internal uint pid,tid;}
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct Startup {
            internal int size;
            internal IntPtr reserved,desktop,title;
            internal uint x,y,w,h,cols,rows,fill,flags;
            internal ushort show,bytes;
            internal IntPtr data,input,output,error;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [System.Runtime.InteropServices.DllImport("advapi32.dll",SetLastError=true)]
        static extern bool CreateRestrictedToken(IntPtr source,uint flags,uint count,ref Group disabled,
            uint deleteCount,IntPtr delete,uint restrictCount,IntPtr restrict,out IntPtr result);
        [System.Runtime.InteropServices.DllImport("advapi32.dll",SetLastError=true)]
        static extern bool SetTokenInformation(IntPtr token,int kind,ref Group value,int length);
        [System.Runtime.InteropServices.DllImport("advapi32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
        static extern bool CreateProcessAsUserW(IntPtr token,string path,System.Text.StringBuilder cmd,
            IntPtr processSecurity,IntPtr threadSecurity,bool inherit,uint flags,IntPtr env,string cwd,ref Startup startup,out Child child);
        static bool StartStandard(IntPtr token)
        {
            if(IntegritySid(token)!="S-1-16-8192")return false;
            using(var id=new System.Security.Principal.WindowsIdentity(token))
                if(id.IsSystem||!id.IsAuthenticated||new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))return false;
            string exe=System.Reflection.Assembly.GetEntryAssembly().Location;
            var si=new Startup{size=System.Runtime.InteropServices.Marshal.SizeOf(typeof(Startup))};
            Child child;
            if(!CreateProcessAsUserW(token,exe,new System.Text.StringBuilder("\""+exe+"\" "+Relaunched),
                IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,Path.GetDirectoryName(exe),ref si,out child))return false;
            CloseHandle(child.thread);CloseHandle(child.process);return true;
        }
        // Only interactive launches with no arguments. Never relay privileged
        // installation, update, recovery, removal or arbitrary command lines.
        internal static bool HandOffInteractive(ref string[] args)
        {
            if(args.Length==1&&args[0]==Relaunched){
                args=new string[0];return false; // normal guard still checks the child
            }
            if(args.Length!=0||!ElevatedInstallerToken)return false;
            try{
                using(var id=System.Security.Principal.WindowsIdentity.GetCurrent()){
                    // Prefer the same user's UAC filtered token, when available.
                    IntPtr ptr=System.Runtime.InteropServices.Marshal.AllocHGlobal(IntPtr.Size);
                    try{
                        int n;
                        if(GetTokenInformation(id.Token,19,ptr,IntPtr.Size,out n)&&n==IntPtr.Size){
                            IntPtr linked=System.Runtime.InteropServices.Marshal.ReadIntPtr(ptr);
                            try{if(StartStandard(linked))return true;}
                            catch(SystemException){}
                            finally{CloseHandle(linked);}
                        }
                    }finally{System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr);}
                    // Admin-only desktops may have no linked token.
                    return StartFiltered(id.Token);
                }
            }catch(SystemException){return false;}
        }
        static bool StartFiltered(IntPtr source)
        {
            var admin=new System.Security.Principal.SecurityIdentifier("S-1-5-32-544");
            var medium=new System.Security.Principal.SecurityIdentifier("S-1-16-8192");
            byte[] data=new byte[admin.BinaryLength+medium.BinaryLength];
            admin.GetBinaryForm(data,0);medium.GetBinaryForm(data,admin.BinaryLength);
            var pin=System.Runtime.InteropServices.GCHandle.Alloc(data,System.Runtime.InteropServices.GCHandleType.Pinned);
            try{
                var group=new Group{sid=pin.AddrOfPinnedObject()};
                var label=new Group{sid=IntPtr.Add(group.sid,admin.BinaryLength),attributes=32};
                IntPtr child;
                if(!CreateRestrictedToken(source,5,1,ref group,0,IntPtr.Zero,0,IntPtr.Zero,out child))return false;
                try{
                    return SetTokenInformation(child,25,ref label,System.Runtime.InteropServices.Marshal.SizeOf(typeof(Group))+medium.BinaryLength)
                        &&StartStandard(child);
                }finally{CloseHandle(child);}
            }finally{pin.Free();}
        }

        [System.Runtime.InteropServices.DllImport("advapi32.dll",SetLastError=true)]
        static extern bool GetTokenInformation(IntPtr token,int informationClass,IntPtr information,int length,out int required);
        internal static bool StandardIntegritySid(string sid)
        {
            int rid;
            return sid!=null&&sid.StartsWith("S-1-16-",StringComparison.Ordinal)&&
                Int32.TryParse(sid.Substring(7),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out rid)&&rid>=0&&rid<12288;
        }
        static string IntegritySid(IntPtr token)
        {
            int bytes;
            // TokenIntegrityLevel (25) returns TOKEN_MANDATORY_LABEL. Its
            // first member is the SID pointer in SID_AND_ATTRIBUTES.
            GetTokenInformation(token,25,IntPtr.Zero,0,out bytes);
            if(bytes<IntPtr.Size||bytes>4096)return null;
            IntPtr buffer=System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes);
            try
            {
                int read;
                if(!GetTokenInformation(token,25,buffer,bytes,out read)||read<IntPtr.Size)return null;
                IntPtr sid=System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer);
                return sid==IntPtr.Zero?null:new System.Security.Principal.SecurityIdentifier(sid).Value;
            }
            finally{System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);}
        }
        static bool HasStandardIntegrity(IntPtr token){return StandardIntegritySid(IntegritySid(token));}
        internal static bool ElevatedInstallerToken
        {
            get
            {
                try
                {
                    using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent())
                        return identity!=null&&identity.IsAuthenticated&&!identity.IsSystem&&
                            new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
                                System.Security.Principal.WindowsBuiltInRole.Administrator)&&
                            IntegritySid(identity.Token)=="S-1-16-12288";
                }
                catch(SystemException){return false;}
            }
        }
        internal static bool IsPrivileged
        {
            get
            {
                try
                {
                    using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent())
                        return identity==null||!identity.IsAuthenticated||identity.IsSystem||
                            new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
                                System.Security.Principal.WindowsBuiltInRole.Administrator)||
                            !HasStandardIntegrity(identity.Token);
                }
                catch(System.Security.SecurityException){return true;}
                catch(System.ComponentModel.Win32Exception){return true;}
                catch(UnauthorizedAccessException){return true;}
                catch(SystemException){return true;}
            }
        }
        internal static int MainBlock(string[] args,bool privileged)
        {
            // Retire the old runas handoff, even when invoked manually.
            if(args.Length>0&&args[0]=="--administrator-restart")return UnsupportedArgument;
            return privileged?AccessDenied:0;
        }
        internal static bool IsRemoval(string[] args)
        {return args.Length==1&&(args[0]=="--uninstall"||args[0]=="--uninstall-worker");}
        internal static bool IsSetupCheck(string[] args)
        {return args.Length==1&&args[0]=="--check";}
        internal static int SetupBlock(string[] args,bool privileged)
        {
            if(IsRemoval(args)||IsSetupCheck(args))return 0;
            if(args.Length!=0)return UnsupportedArgument;
            return privileged?AccessDenied:0;
        }
        internal static int UpdaterBlock(bool privileged)
        {
            // No privileged update request is issued by the normal app.
            // Do not let a user-writable update workspace become a high
            // privilege file writer (publisher verification is separate).
            return privileged?AccessDenied:0;
        }
        internal static int InstallerBlock(string[] args,bool privileged,bool elevatedInstallerToken)
        {
            if(args.Length==2&&args[0]=="--elevated-install")
                return privileged&&elevatedInstallerToken?0:AccessDenied;
            if((args.Length==1&&args[0]=="--inspect-package-source")||
                (args.Length==2&&args[0]=="--validate-target"))return 0;
            if(args.Length!=0&&!(args.Length==1&&args[0]=="--verify-package")&&
                !(args.Length==2&&args[0]=="--install-fixture"))return UnsupportedArgument;
            return privileged?AccessDenied:0;
        }
    }
    public static class AppChannel
    {
        public const bool HasThemedUi = true;
        public const bool IsDevelopment = false;
        public const string Id = "release", Label = "일반";
        public static string Profile { get { return "CampaignHangar"; } }
        public const string StorageFolder = "CampaignStorage", DownloadsFolder = "Downloads";
        public const string ReleasePath = "/gunee0229-png/campaign-hangar/releases/download/";
    }
    public sealed class AppRelease
    {
        public string version, url, sha256, notes, channel;
        public string publisherKeyId, publisherSignature;
        // Optional exact-package recovery authorization. An absent proof
        // preserves the original v1 pinned-signature protocol.
        public string recoveryProof;
        public long size;
    }
    internal static class AppPublisherTrust
    {
        // Locally approved, separately provisioned publisher public keys. Pins may ONLY be populated from
        // separately approved publisher public keys, not the release server,
        // environment variables, a downloaded manifest or a local setting.
        // Separate release/development pins; no private key or runtime pin override.
        const string ReleaseModulus="0qbJ5JAs/GYQfCbL6kh4z8rCsaKE4HB3lDlsS39HAs4H4jzeAMqnlGj4Q0Tl2aqkZmVJOcFLHIT7Ry6VQLhbiFm8GVHDkjCC91lVqYDwVM7frcj/v9mwhY93b+UQyqQP0uJbWO+sSELhtrESAGWONG/Y16v47bOsyH1QZ/S1VjcrGPmAETi4fQ6K/s/RVst5XdVgOdERsSpyAWp2JRQINIseneN8pA+lsu4lmB+4IvMnEzxwlF79eOTBjMSddlBs3tDnovBQcx5YsyS1GsaJpaCtCuBLUWjfn0GPfrZzLCMtPZVduo9zJgsWbPmhCXsN1oL+GgahrUUY+NOJbjmQ0JuCiJGDYiLEJsMoHr2c3rhaClBHQr5afpT0NP2jIJN5GLsz+1VCCj+SG+evvACf6+ZyX0FS27bYi6PTbpGVcuMWq2uflVZUVBlwJE6bxn2PDiM/tbrdtThyOIRYSsyzQ3CorSK/BNh4Qu12gUFVLdMxnpwB17LMHuPrIZ35tVzd",DevelopmentModulus="7pnTS3TBEC0tywsw2bb2vPGuUJ98LRCSLhWdh/3Te/YL7GJi66/PQH8BN1jGMLqPyR7QZQ2s7wl5ofQjTGdZMNtiDOrE6CVCp2w5+n0tYaxvgNBQlKEJC9WLr9KJnbE9PmGQP6sygR+pmoqrVjWi2hrqu+H7ZC9Ln6ZijE6CidxzP5QBPPJQojQzeEmJ3KJ3Luy/+IGbCWjLW8gOZus11Zs90kk+PnO9M6C6wYEq/crSS/LLy3iHX76lnIAxxJ+39YNT0oBdBN+Trz1Rev6NqtyiVwUurxvvVia9w0PSogxa3n4vISKX3Gj/pSp1y4rzzTD3IO4FKO/OK1o/JBseYGTls+Uzf19rr4ffXaVAcYixGBxtyftg0fX51iVBgNqy3DhhyJMwxwvr7sHpRfYJUcPf5FG9zKl7+J6SSeNSLxjDjx90iQeaA7x2MLTtF2Ji901xDqW9aIu5tdM4+n9krv0/0bxJ6g12+coK7Ud2jTdlAEZ9UM8zQZ3Lnwt/71ah";
        const string PublicExponent="AQAB";
        // Owner-approved public anchors from the verified 2026-12-15 recovery archive.
        // Only public moduli are embedded; existing publisher pins remain unchanged.
        // Each nonempty value must be three distinct RSA public moduli in
        // fixed custody order. Never populate from a manifest or a setting.
        const string ReleaseRecoveryRoots="wOOY5rpSETg24QOd3PtSQvUmeN6ObzMsQyttGoK0ELtzNBxGS8yGywsePEOZbwIp8lc9Yha3kPV8vZZnOSwYlP06QgM3S01UYxs7KEZl+eZC0Tc6gWa/kbtYXzoidB7hbi2K5eDo/BG7ZGx6Kil3ns2Gx01JXail/L22JwcTUtPJT9mM8fG4/ZSVwRtwyFcpnYRG3Nqy4FKMwd8mbtEs6wpjR0O+nHMD8EdKZqIdcdYgIut2cXSKrlzznI/UIrwVlMVQK5Zq5O7IxseMRDCC/u+lk4pXdhMdAgO+xVAmEqrIGdCLRhPGCVipfSN3lRQ6Og2Sh7MN1t+vaQTbJhTZ7TTBf3ihYQzduBEEpmPyZrJ+J9bSP4zg5k4cSMq/vwwNqI4XbzDN1OeRzLJpsVVEYQSvTyGZAZqHFYSLIJ9dqyPsJ0A4ynhGeqqNtkGg6ONOPrEBNCGyxLfEg+wzTVJoJbNXuCoEC5J5BjZ927SV/BK9ZTRl2gQ5yIWaH+2Nrm6Z;wGyNROZx39Yon46xgvbBiltJe4yOjledyP9jy9u7nI8tGpnEZN3Mp1ugJgjkafM/z1HkO/8jevq762lBRTtrDg6Zj9V9gYyfQOQPSO4fXy3j+VsRTtUO8WIfG1NlfPDmYS77buzyWd2cGZxWCk/3a7Gg8K2DXY998zLUaGaj0mQqsbbKocJ/UOyIrAkSd68/bSdJAWiifNuaXFuoCdmAgqa3XN8VG+YBIlKzHDjuoWIHL7fpTLn//58fpEfwsnAWNoLU6n5tk8acDSTqFO2jzZAo0xQa+4z+hZD4Y/d0OAho98iQojZKpFdGlTcNbsh+cA7F6JDMqg88kn656XCHLnQdl25WpT7clD4V3YdsuAY5klcO4pBFV5VabXEirLf/tE4xgBap70nYhN0AtYvW3YNcD9NK4YiJdawWCHe3RP5f43K5EmqIHooo5igSMbh0iLmzsWrLem8+QeBFXOOKK0B1dtr9hDWwbGJxHHsdCaw4HurdfZfBNbY+TtR25unh;mBvfv5R7N/PQiYyGSVMN3tPbtJdz2pDCvRYxyjpvMXVGWfamvWI52Ka2YX6mPbyBEVnTOCt5aZeRw77b4MN2bzkC7MyYfaaJQ9cZJxc41zS/jOzEO6tPV3otR/rByT8EJXJfjrk8RLi12Pr+8X1z5iVXHCIRrjSu5W1O9tlenN6ioQhfK8AZ6rNEqvNIzvCMopYw6PppUUztkN+FQs9JmYXNSUp3YCBQ7R7zzCPcujWZwqBPWxuRl2D1aPjF8s8os/lyOA1uJdiEuae5M6StDaoxOrf36RpxePST0bPdBaumfMEXVP+ZAuyfvtxxQ+rKwNywTGtgGZJwrrKttMYFRzNo1Z4kRsP1PXK3Q4CBedvA3SMDIh+Os4Qv/jhLua/LTwn/NGNTvIFmVrzSj76NYwCBVUQPga7gLCLfZLVtdzKkLHe3HqCnNmp4VBoNXxz8VsmsgGmRoMpjuU+1ONNJ0GX96W1xgwSwPDLbXWxBGkXwJjH70WX2YSQeT7BTV0dp";
        const string DevelopmentRecoveryRoots="uBypetZWko9YHssZ0DgjyEvFrVrkdD4kIe002shI70qo/XvOuwHeGreJnM+fFFDOoEdS1i1JUPWFsZ6vEz6Lvxry3mv5yWZhhyG9kJNO2CbZse8e8MuXF5Kv+X1neJSI0zAiOVHQCA1fuX3thhHnOg4TXoDBs1AqUPQPWxuxNUD9uwpNw0gDHzOU2uFPc6sO8cjjbFwH4pHYVslUaC19xPTuSGEmatfBj0Ir/UWl2KROIGN/BtkSPHYug5GmvWODHz2kyvd7K3SHB/3YCD+QS5nGPt8n7HTe1zMzTdXCpW6Zc/9fNBMUvPprUpuB2ghP1Z4AZQIELEJztojCHMPBf8fwJVgsXJ+KJWcw//i0412b4yJWnvQ0ObmsTmjO3GtH0dPgqKS52d6NaTB7fzw3Xf708kL9IAepTw4cuPXIJ+2X2BAP7eCyZfD3Fw/0EPwVUPXS4aG6X7n8RLwpIhg9oXOOEVOyWnPu1qZo57LX8XVIxusRxyv7f6S31W+jIx7p;3B1FimE2SuuabIkJvw3xOQAnRIEw3RHQEchISc5mEbvY6Fcorhtd85XpLY9EJWAIqEBkMRTwOWAsXZ629N/GmjISdyycJiStU+NiCm21Qg6bQrEiG0JLxJYyMPNmcQ8gzE0sv/yVCwI08kEsl0L0P1SEi/tn0fCAW/5EGZdF4146Wc8Y0NzV3NzEpP9GuHEOst5GE/PLQXp0In5Ify2jMXc27Ituh9mNyhCY1wbp/B2sTygWWc5ZrFUkkMKX+JSAPgoKCu1n7+2Dd51nJG+NCU6f+tcwERiBGw72aR8SdvXdbswkEcHy3No2V3ZXl95DkZ5sxdPkcV9j8NK4HqX7gbJO07yESasyfBI4SolJt9aBvIP9blvPXOst7rOQlZcoXIbDB/ZR4z/wugeTe4QEdIOwtD4JCoge16QLpxzA9DrtPiwV33L1SG5TFNY5bxnyHkcEpyhCZi0DUEYpOPUcrxy4I5ZX5wwWIQ0Ycl7aIr1ZhdOcA/j+2H+dYE2rLqoN;3PpP2vHZ2oJh1TbghtRXqCUdUJLP1QxNvRx7xYv5qbAve/rSogg0FnNYFqghCL+4uEC2aViaie5EbAp9ZIHmA6XkKfxBCAAeeuYwSB5H3W55HN712aZF6Eq20NeltrpnJWem6Ar1QvQ4rGU+zm0+C78AChh5Rph4jEFM0cDC/kpiH/+64T6ky1ZsBOF12WYL+Q+9Bg+M2CFrUc6k26mcucNKo5hvvz4YZ2WPHLXFzh7dpZ/Xe4TQzsSjhpcO0YiLNGDY1vGJjzKHig6ePORAYdcEezaGRT14rcWJ9J9bCGsP5dz+RKMzsKS1Xg94aVQenf/tMSIRcRKdBr0ciNgECMstVy66lSNXkjOMg2eE33c+HBQ2GfKwmiN8W4hN1+7klHrtgqU89Hhkh4zhEhnYIKqok1JwMhQjJ0IFrpi8VHNs49vIwIhpc/INmyVowwP0lRqvFf248snLI77e92jDdQWu40lcssxyjLZwP2mvDCtCEdELGXdo91Ul96/lchTV";
        internal const string UnprovisionedNotice="앱 업데이트 게시자 공개키가 아직 승인·등록되지 않았습니다. 현재 설치본을 유지합니다.";
        static string Modulus {get{return AppChannel.IsDevelopment?DevelopmentModulus:ReleaseModulus;}}
        internal static void RequireProvisioned()
        {
            if(String.IsNullOrEmpty(Modulus))throw new InvalidDataException(UnprovisionedNotice);
        }
        static void Field(BinaryWriter writer,string value)
        {
            byte[] bytes=new System.Text.UTF8Encoding(false,true).GetBytes(value??"");
            // Explicit little-endian length framing: no separator, JSON
            // formatting, locale or field-order ambiguity in signed bytes.
            writer.Write(bytes.Length);writer.Write(bytes);
        }
        static string Hex(byte[] bytes)
        {return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
        static void ValidatePublicKey(RSAParameters key)
        {
            if(key.Modulus==null||(key.Modulus.Length!=384&&key.Modulus.Length!=512)||
                (key.Modulus[0]&0x80)==0||key.Exponent==null||
                !key.Exponent.SequenceEqual(new byte[]{1,0,1})||
                key.D!=null||key.P!=null||key.Q!=null||key.DP!=null||key.DQ!=null||key.InverseQ!=null)
                throw new InvalidDataException("승인된 RSA 공개키 형식이 아닙니다.");
        }
        static string KeyId(RSAParameters key)
        {
            ValidatePublicKey(key);
            using(var buffer=new MemoryStream())
            using(var writer=new BinaryWriter(buffer))
            using(var sha=SHA256.Create())
            {
                Field(writer,"CampaignHangar/publisher-key/RSA/v1");
                writer.Write(key.Modulus.Length);writer.Write(key.Modulus);
                writer.Write(key.Exponent.Length);writer.Write(key.Exponent);
                writer.Flush();return Hex(sha.ComputeHash(buffer.ToArray()));
            }
        }
        static byte[] SignedBytes(AppRelease release)
        {
            using(var buffer=new MemoryStream())
            using(var writer=new BinaryWriter(buffer))
            {
                Field(writer,"CampaignHangar/app-release/RSA-SHA256/v1");
                Field(writer,release.channel);
                Field(writer,release.version);
                Field(writer,release.url);
                Field(writer,release.sha256);
                writer.Write(release.size);
                Field(writer,release.notes??"");
                Field(writer,release.publisherKeyId);
                writer.Flush();return buffer.ToArray();
            }
        }
        static void Verify(AppRelease release,RSAParameters key)
        {
            ValidatePublicKey(key);
            if(release.channel!=AppChannel.Id||release.publisherKeyId!=KeyId(key)||
                String.IsNullOrEmpty(release.publisherSignature)||release.publisherSignature.Length>700)
                throw new InvalidDataException("앱 업데이트의 승인된 게시자 서명을 확인하지 못했습니다.");
            try
            {
                byte[] signature=Convert.FromBase64String(release.publisherSignature);
                if(signature.Length!=key.Modulus.Length||Convert.ToBase64String(signature)!=release.publisherSignature)
                    throw new InvalidDataException("앱 업데이트 서명 형식이 올바르지 않습니다.");
                using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey}))
                {
                    rsa.PersistKeyInCsp=false;rsa.ImportParameters(key);
                    if(!rsa.VerifyData(SignedBytes(release),CryptoConfig.MapNameToOID("SHA256"),signature))
                        throw new InvalidDataException("앱 업데이트 게시자 서명이 일치하지 않습니다.");
                }
            }
            catch(FormatException e){throw new InvalidDataException("앱 업데이트 서명 형식이 올바르지 않습니다.",e);}
            catch(CryptographicException e){throw new InvalidDataException("앱 업데이트 게시자 서명을 확인하지 못했습니다.",e);}
        }
        internal static void VerifyPinned(AppRelease release)
        {
            RequireProvisioned();
            var pinned=new RSAParameters{Modulus=Convert.FromBase64String(Modulus),Exponent=Convert.FromBase64String(PublicExponent)};
            if(String.IsNullOrEmpty(release.recoveryProof))Verify(release,pinned);
            else VerifyRecovery(release,pinned,DateTime.UtcNow);
        }
        // One exact recovery package, not an open-ended key delegation.
        // Roots authorize this package and successor together. The package
        // must itself contain the new reviewed pinned client. No downloaded
        // trust state, authority cache, or mutable on-disk key override.
        static InvalidDataException InvalidRecovery()
        {
            return new InvalidDataException("게시자 복구 승인을 확인하지 못했습니다. 기존 설치본을 유지합니다.");
        }
        static RSAParameters[] ParseRecoveryRoots(string pins)
        {
            if(String.IsNullOrEmpty(pins))return new RSAParameters[0];
            string[] parts=pins.Split(';');
            if(parts.Length!=3||parts.Distinct(StringComparer.Ordinal).Count()!=3)throw InvalidRecovery();
            var keys=parts.Select(s=>{
                byte[] m=Convert.FromBase64String(s);
                if(Convert.ToBase64String(m)!=s||s==ReleaseModulus||s==DevelopmentModulus)throw InvalidRecovery();
                var k=new RSAParameters{Modulus=m,Exponent=Convert.FromBase64String(PublicExponent)};
                ValidatePublicKey(k);return k;
            }).ToArray();
            return keys;
        }
        static byte[] ReadRecoveryField(BinaryReader r,int min,int max)
        {
            int n=r.ReadInt32();if(n<min||n>max)throw InvalidRecovery();
            byte[] b=r.ReadBytes(n);if(b.Length!=n)throw InvalidRecovery();return b;
        }
        static byte[] RecoveryStatement(AppRelease release,string oldKeyId,long from,long until)
        {
            using(var m=new MemoryStream())using(var w=new BinaryWriter(m))
            {
                Field(w,"CampaignHangar/exact-package-recovery/RSA-SHA256/v1");
                Field(w,oldKeyId);w.Write(from);w.Write(until);
                byte[] b=SignedBytes(release);w.Write(b.Length);w.Write(b);
                w.Flush();return m.ToArray();
            }
        }
        static bool RootApproves(RSAParameters root,byte[] statement,byte[] signature)
        {
            if(signature.Length!=root.Modulus.Length)return false;
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey}))
            {
                rsa.PersistKeyInCsp=false;rsa.ImportParameters(root);
                return rsa.VerifyData(statement,CryptoConfig.MapNameToOID("SHA256"),signature);
            }
        }
        static void VerifyRecovery(AppRelease release,RSAParameters pinned,DateTime now)
        {
            // All failures are terminal for this envelope. Never fall back
            // to the ordinary publisher after a rejected recovery proof.
            try
            {
                var releaseRoots=ParseRecoveryRoots(ReleaseRecoveryRoots);
                var devRoots=ParseRecoveryRoots(DevelopmentRecoveryRoots);
                var roots=AppChannel.IsDevelopment?devRoots:releaseRoots;
                if(roots.Length!=3||releaseRoots.Select(KeyId).Intersect(devRoots.Select(KeyId),StringComparer.Ordinal).Any())
                    throw InvalidRecovery();
                Version v;
                if(now.Kind!=DateTimeKind.Utc||release.channel!=AppChannel.Id||
                    !Version.TryParse(release.version,out v)||v.ToString()!=release.version||
                    v<=AppUpdate.Current||release.url!=AppUpdate.PackageUrl(release.version))
                    throw InvalidRecovery();
                string proof=release.recoveryProof;
                if(String.IsNullOrEmpty(proof)||proof.Length>4096)throw InvalidRecovery();
                byte[] bytes=Convert.FromBase64String(proof);
                if(Convert.ToBase64String(bytes)!=proof||bytes.Length>3072)throw InvalidRecovery();
                using(var m=new MemoryStream(bytes,false))using(var r=new BinaryReader(m))
                {
                    if(r.ReadInt32()!=1)throw InvalidRecovery();
                    long from=r.ReadInt64(),until=r.ReadInt64();
                    if(from<=0||until> DateTime.MaxValue.Ticks||until<=from||
                        until-from>TimeSpan.FromDays(7).Ticks||now.Ticks<from||now.Ticks>=until)throw InvalidRecovery();
                    var next=new RSAParameters{Modulus=ReadRecoveryField(r,384,512),Exponent=Convert.FromBase64String(PublicExponent)};
                    ValidatePublicKey(next);
                    string id=KeyId(next);
                    if(id==KeyId(pinned)||id==KeyId(new RSAParameters{Modulus=Convert.FromBase64String(AppChannel.IsDevelopment?ReleaseModulus:DevelopmentModulus),Exponent=Convert.FromBase64String(PublicExponent)})||
                        releaseRoots.Concat(devRoots).Any(k=>KeyId(k)==id)||release.publisherKeyId!=id)
                        throw InvalidRecovery();
                    if(r.ReadInt32()!=2)throw InvalidRecovery();
                    byte[] statement=RecoveryStatement(release,KeyId(pinned),from,until);
                    int first=r.ReadInt32();
                    if(first<0||first>=roots.Length||!RootApproves(roots[first],statement,ReadRecoveryField(r,384,512)))throw InvalidRecovery();
                    int second=r.ReadInt32();
                    if(second<=first||second>=roots.Length||!RootApproves(roots[second],statement,ReadRecoveryField(r,384,512))||m.Position!=m.Length)
                        throw InvalidRecovery();
                    // Existing v1 publisher signature and package checks are
                    // still mandatory, now under the exact approved successor.
                    Verify(release,next);
                }
            }
            catch(FormatException){throw InvalidRecovery();}
            catch(CryptographicException){throw InvalidRecovery();}
            catch(EndOfStreamException){throw InvalidRecovery();}
        }
    }
    public static partial class AppUpdate
    {
        // The exact official 0.2.5.6 archive triggered a confirmed Defender
        // Trojan detection on 2026-11-17. This is a release hold, not a claim
        // about false positives. Do not retry or silently bypass the detection
        // when this manifest is presented to an updater.
        public const string HeldPackageSha256 =
            "d0c183356be3b26f77136fd4899a0064c9eda514a5f5d21b9ec70940a31b7f0b";
        const string Held111PackageSha256 =
            "3d7dac553ba6c5c4f447a0632b83641e8f84dd23a6eb220c1607c9b0a04da420";
        public static bool IsHeldRelease(AppRelease release)
        {
            return release != null &&
                (String.Equals(release.sha256, HeldPackageSha256,
                    StringComparison.OrdinalIgnoreCase) ||
                String.Equals(release.sha256, Held111PackageSha256, StringComparison.OrdinalIgnoreCase) ||
                ((release.channel ?? "release") == "release" &&
                String.Equals(release.version, "0.2.5.6", StringComparison.Ordinal)));
        }
        // Windows may actively quarantine or block a package during download,
        // hashing or extraction (ERROR_VIRUS_INFECTED / ERROR_VIRUS_DELETED).
        // Report the *block*, never infer malware versus false positive and
        // never offer exclusions, restoration, or disabling protection.
        public static string SecurityBlockMessage(Exception error)
        {
            int depth = 0;
            for (Exception current = error; current != null && depth++ < 8;
                current = current.InnerException)
            {
                int code = current.HResult;
                var native = current as Win32Exception;
                if (code == unchecked((int)0x800700E1) ||
                    code == unchecked((int)0x800700E2) ||
                    (native != null && (native.NativeErrorCode == 225 ||
                        native.NativeErrorCode == 226)))
                    return "보안 프로그램이 업데이트 파일을 차단하여 설치를 중단했습니다. " +
                        "Windows 보안의 보호 기록에서 탐지명과 파일명을 확인하고 개발자에게 알려 주세요. " +
                        "악성인지 오탐인지 확인하기 전에는 실행하거나 차단을 해제하지 마세요. " +
                        "공식 분석에서 오탐으로 확인되고 파일 출처와 확인값이 일치하는 경우에만 " +
                        "해당 파일의 '장치에서 허용'을 검토할 수 있습니다. " +
                        "전체 백신 실시간 감시 해제나 폴더 전체 제외는 권장하지 않습니다.";
            }
            return null;
        }
        public const string Origin = "https://github.com";
        public static readonly string Manifest = AppChannel.IsDevelopment
            ? Origin + AppChannel.ReleasePath + "latest.json"
            : Origin + "/gunee0229-png/campaign-hangar/releases/latest/download/latest.json";
        public static readonly Version Current = typeof(AppUpdate).Assembly.GetName().Version;
        // Display a semantic release label without weakening the exact
        // four-component version used by packages, signatures and receipts.
        internal static string DisplayVersion(string value)
        {
            Version version;
            return Version.TryParse(value,out version)&&version.Revision==0?version.ToString(3):value;
        }
        public const long MaximumPackage = 100 * 1024 * 1024;
        // The legacy transport and the signed destination have separate inventories.
        internal static string[] InstallFiles { get { return Files; } }
        public static readonly string[] Files = new[] {
            "CampaignHangar.exe", "CampaignHangar.exe.config", "CampaignHangarSetup.exe", "CampaignHangarUpdater.exe",
            "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll",
            "THIRD-PARTY-NOTICES.txt", "WebView2-LICENSE.txt", "assets/archive.ico", "assets/archive.png",
            "assets/hangar.jpg", "assets/catalogue.js", "assets/campaign-wol.png", "assets/campaign-hots.png",
            "assets/campaign-lotv.png", "assets/campaign-nco.png"
        }
        .Concat(UiFiles()).ToArray();
        public static string PackageUrl(string version)
        {
            return Origin + AppChannel.ReleasePath + (AppChannel.IsDevelopment ? "" : "v" + version + "/") +
                "CampaignHangar-" + version + ".zip";
        }
        public static AppRelease Parse(string text)
        {
            var release = new JavaScriptSerializer { MaxJsonLength = 32768 }.Deserialize<AppRelease>(text);
            Version version;
            Uri url;
            if (release == null || !Version.TryParse(release.version, out version) ||
                (release.channel ?? "release") != AppChannel.Id ||
                !Uri.TryCreate(release.url, UriKind.Absolute, out url) || url.GetLeftPart(UriPartial.Authority) != Origin ||
                !url.AbsolutePath.StartsWith(AppChannel.ReleasePath, StringComparison.Ordinal) ||
                (!AppChannel.IsDevelopment && release.url != PackageUrl(release.version)) ||
                !url.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal) ||
                !String.IsNullOrEmpty(url.Query) || !String.IsNullOrEmpty(url.Fragment) || !String.IsNullOrEmpty(url.UserInfo) ||
                release.size <= 0 || release.size > MaximumPackage ||
                release.sha256 == null || !System.Text.RegularExpressions.Regex.IsMatch(release.sha256, "^[a-fA-F0-9]{64}$") ||
                (release.notes ?? "").Length > 6000 ||
                (release.publisherKeyId??"").Length>64 ||
                (release.publisherSignature??"").Length>700 ||
                (release.recoveryProof??"").Length>4096)
                throw new InvalidDataException("앱 업데이트 배포 정보를 확인할 수 없습니다.");
            if (IsHeldRelease(release))
                throw new InvalidDataException(
                    "이 앱 업데이트는 보안 프로그램 탐지가 보고되어 배포를 중단했습니다. " +
                    "기존 설치본을 유지하고 검증된 새 버전이 제공될 때까지 설치하지 마세요.");
            return release;
        }
        // Parse alone is deliberately a structural check for notification
        // fixtures. Every real network/package/install boundary authenticates.
        public static AppRelease ParseAuthenticated(string text)
        {
            var release=Parse(text);
            AppPublisherTrust.VerifyPinned(release);
            return release;
        }
        static AppRelease Snapshot(AppRelease release)
        {
            return Parse(new JavaScriptSerializer{MaxJsonLength=32768}.Serialize(release));
        }
        static AppRelease Authenticate(AppRelease release)
        {
            var copy=Snapshot(release);AppPublisherTrust.VerifyPinned(copy);return copy;
        }
        public static bool IsNewer(AppRelease release) { return new Version(release.version) > Current; }
        // The helper can be older than the installed application. Its own
        // assembly version is not a sufficient anti-downgrade boundary.
        internal static void RequireNewerInstallVersion(string installedExe,string incomingVersion,
            string expectedSha=null)
        {
            Version incoming,installed;
            if(!Version.TryParse(incomingVersion,out incoming)||incoming.ToString()!=incomingVersion)
                throw new InvalidDataException("인증된 업데이트 버전이 올바르지 않습니다.");
            RejectReparsePath(installedExe);
            using(var f=new FileStream(installedExe,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(expectedSha!=null)
                {
                    using(var hash=SHA256.Create())
                        if(!String.Equals(BitConverter.ToString(hash.ComputeHash(f)).Replace("-","").ToLowerInvariant(),
                            expectedSha,StringComparison.Ordinal))
                            throw new InvalidDataException("업데이트 대상 백업 확인값이 다릅니다.");
                }
                var info=System.Diagnostics.FileVersionInfo.GetVersionInfo(installedExe);
                if(info.ProductName!="CampaignHangar."+AppChannel.Id||
                    !Version.TryParse(info.FileVersion,out installed)||
                    installed.ToString()!=info.FileVersion)
                    throw new InvalidDataException("업데이트 대상 설치본의 버전 또는 채널이 일치하지 않습니다.");
                if(incoming<=installed)
                    throw new InvalidDataException("현재 설치본보다 최신 버전이 아니므로 자동 업데이트하지 않습니다.");
            }
        }
        static HttpWebResponse Response(string url)
        {
            for(int hop=0;hop<5;hop++){
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.AllowAutoRedirect = false; request.Timeout = 15000; request.ReadWriteTimeout = 15000;
                request.UserAgent = "CampaignHangar/" + Current;
                var response = (HttpWebResponse)request.GetResponse();
                if(response.StatusCode==HttpStatusCode.OK)return response;
                int status=(int)response.StatusCode;
                string location=response.Headers["Location"];
                response.Dispose();
                Uri next;
                if((status!=301&&status!=302&&status!=303&&status!=307&&status!=308)||
                    !Uri.TryCreate(new Uri(url),location,out next)||next.Scheme!="https"||
                    !next.IsDefaultPort||!String.IsNullOrEmpty(next.UserInfo)||
                    !(next.Host=="github.com"&&next.AbsolutePath.StartsWith("/gunee0229-png/campaign-hangar/releases/",StringComparison.Ordinal)||
                      next.Host=="release-assets.githubusercontent.com"||next.Host=="objects.githubusercontent.com"))
                    throw new IOException("허용되지 않은 업데이트 이동 주소입니다.");
                url=next.AbsoluteUri;
            }
            throw new IOException("업데이트 이동 횟수 제한을 초과했습니다.");
        }
        public static AppRelease Check()
        {
            AppPublisherTrust.RequireProvisioned();
            using (var response = Response(Manifest))
            using (var stream = response.GetResponseStream())
            using (var output = new MemoryStream())
            {
                CopyBounded(stream, output, 32768);
                return ParseAuthenticated(new System.Text.UTF8Encoding(false,true).GetString(output.ToArray()).TrimStart('\uFEFF'));
            }
        }
        public static void CopyBounded(Stream source, Stream destination, long limit)
        { CopyLimited(source, destination, limit); }
        static long CopyLimited(Stream source, Stream destination, long limit)
        {
            byte[] buffer = new byte[65536]; long total = 0; int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            { total += count; if (total > limit) throw new InvalidDataException("업데이트 파일 크기 제한을 초과했습니다."); destination.Write(buffer, 0, count); }
            return total;
        }
        internal static void CopyExact(Stream source, Stream destination, long length)
        {
            if (CopyLimited(source, destination, length) != length)
                throw new InvalidDataException("업데이트 파일의 실제 길이가 선언된 길이와 다릅니다.");
        }
        internal static string CopyAndHashExact(Stream source,Stream destination,long length)
        {
            byte[] buffer=new byte[65536];long total=0;int count;
            using(var hash=SHA256.Create())
            {
                while((count=source.Read(buffer,0,buffer.Length))>0)
                {
                    total+=count;
                    if(total>length)throw new InvalidDataException("업데이트 파일 크기 제한을 초과했습니다.");
                    hash.TransformBlock(buffer,0,count,buffer,0);
                    destination.Write(buffer,0,count);
                }
                if(total!=length)throw new InvalidDataException("업데이트 파일의 실제 길이가 선언된 길이와 다릅니다.");
                hash.TransformFinalBlock(new byte[0],0,0);
                return BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        internal static void RejectReparsePath(string path)
        {
            for (string current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("연결된 파일이나 폴더에는 앱 업데이트를 진행하지 않습니다.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
        public static string Hash(string path)
        {
            using (var file = File.OpenRead(path))
                return HashStream(file);
        }
        internal static string HashStream(Stream file)
        {
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(file)).Replace("-","").ToLowerInvariant();
        }
        internal sealed class ProductFileProof
        {
            internal string hash,identity;
        }
        internal static ProductFileProof CaptureProductFile(string path)
        {return CapturePinnedProductFile(path,null);}
        internal static ProductFileProof CapturePinnedProductFile(string path,AppUninstall.RecoveryDirectoryPin directory)
        {
            RejectReparsePath(path);
            try
            {
                if((File.GetAttributes(path)&FileAttributes.Directory)!=0)
                    throw new IOException("설치 파일 위치에 폴더가 있습니다: "+Path.GetFileName(path));
            }
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
            using(var parents=new AppUninstall.ProductParentPins(path,directory))
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(path,file.SafeFileHandle);
                var proof=new ProductFileProof{identity=AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(file),hash=HashStream(file)};
                parents.Verify();return proof;
            }
        }
        internal static byte[] ReadProductFile(string path,int maximum,out ProductFileProof proof)
        {return ReadPinnedProductFile(path,maximum,null,out proof);}
        internal static byte[] ReadPinnedProductFile(string path,int maximum,AppUninstall.RecoveryDirectoryPin directory,out ProductFileProof proof)
        {
            RejectReparsePath(path);proof=null;
            try
            {
                if((File.GetAttributes(path)&FileAttributes.Directory)!=0)
                    throw new IOException("설치 파일 위치에 폴더가 있습니다: "+Path.GetFileName(path));
            }
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
            using(var parents=new AppUninstall.ProductParentPins(path,directory))
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var bytes=new MemoryStream())
            {
                AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(path,file.SafeFileHandle);
                string identity=AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(file);
                if(file.Length>maximum)throw new InvalidDataException("설치 기록의 크기가 올바르지 않습니다.");
                CopyBounded(file,bytes,maximum);bytes.Position=0;
                proof=new ProductFileProof{identity=identity,hash=HashStream(bytes)};
                parents.Verify();return bytes.ToArray();
            }
        }
        internal static bool SameProductFile(ProductFileProof actual,ProductFileProof expected,bool renamed=false)
        {
            if(actual==null||expected==null)return actual==expected;
            if(actual.hash!=expected.hash)return false;
            if(!renamed)return actual.identity==expected.identity;
            // ReplaceFile may transfer the predecessor's creation time.
            return String.Join(":",actual.identity.Split(':').Take(3))==
                String.Join(":",expected.identity.Split(':').Take(3));
        }
        // Write the replacement completely on the same volume before the
        // atomic name change. An interrupted copy leaves the old target intact.
        internal static void RequireCurrentFile(string target,string expected,string identity=null)
        {
            var current=CaptureProductFile(target);
            if((current==null?null:current.hash)!=expected||
                (identity!=null&&(current==null||current.identity!=identity)))
                throw new IOException("업데이트 대상 파일이 변경되어 교체하지 않습니다: "+Path.GetFileName(target));
        }
        internal static string ReplaceVerifiedFile(string source,string target,string expected,
            bool requireCurrent=false,string expectedCurrent=null,string expectedIdentity=null,
            AppUninstall.RecoveryDirectoryPin sourceDirectoryPin=null,string expectedSourceIdentity=null,
            Action<ProductFileProof> recordCandidate=null)
        {
            RejectReparsePath(source);RejectReparsePath(target);
            var previous=CaptureProductFile(target);
            if(requireCurrent&&((previous==null?null:previous.hash)!=expectedCurrent||
                (expectedIdentity!=null&&(previous==null||previous.identity!=expectedIdentity))))
                throw new IOException("업데이트 대상 파일이 변경되어 교체하지 않습니다: "+Path.GetFileName(target));
            using(var sourceParents=new AppUninstall.ProductParentPins(source,sourceDirectoryPin))
                return PublishProductFile(target,expected,previous,output=>{
                    using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(source,input.SafeFileHandle);
                        string identity=AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(input);
                        if(expectedSourceIdentity!=null&&identity!=expectedSourceIdentity)
                            throw new IOException("설치 원본 파일의 식별 정보가 변경되었습니다.");
                        input.CopyTo(output);
                    }
                    sourceParents.Verify();
                },sourceParents.Verify,recordCandidate);
        }
        // An unpublished backup tree needs no second temporary filename.
        // CreateNew plus a flushed, verified same-handle copy preserves
        // evidence without exceeding the path budget of nested assets.
        internal static string CopyVerifiedNewFile(string source,string target,string expected,
            string expectedSourceIdentity,AppUninstall.RecoveryDirectoryPin sourceDirectoryPin=null)
        {
            RejectReparsePath(source);RejectReparsePath(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using(var sourceParents=new AppUninstall.ProductParentPins(source,sourceDirectoryPin))
            using(var targetParents=new AppUninstall.ProductParentPins(target))
            using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(source,input.SafeFileHandle);
                string identity=AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(input);
                if(expectedSourceIdentity!=null&&identity!=expectedSourceIdentity)
                    throw new IOException("백업 원본 파일의 식별 정보가 변경되었습니다.");
                using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(target,output.SafeFileHandle);
                    input.CopyTo(output);output.Flush(true);output.Position=0;
                    if(HashStream(output)!=expected)throw new IOException("백업 확인값이 일치하지 않습니다.");
                    string result=AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(output);
                    sourceParents.Verify();targetParents.Verify();return result;
                }
            }
        }
        internal static string PublishProductBytes(string target,byte[] bytes,ProductFileProof previous,Action validate=null,
            Action<ProductFileProof> recordCandidate=null)
        {
            string hash;
            using(var stream=new MemoryStream(bytes,false))hash=HashStream(stream);
            return PublishProductFile(target,hash,previous,output=>output.Write(bytes,0,bytes.Length),validate,recordCandidate);
        }
        static string PublishProductFile(string target,string expected,ProductFileProof previous,
            Action<FileStream> write,Action validate,Action<ProductFileProof> recordCandidate)
        {
            RejectReparsePath(target);
            if(!SameProductFile(CaptureProductFile(target),previous))
                throw new IOException("설치 기록 또는 대상 파일이 변경되었습니다.");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temporary=Path.Combine(Path.GetDirectoryName(target),".chu-"+Guid.NewGuid().ToString("N")+".tmp");
            string displaced=Path.Combine(Path.GetDirectoryName(target),".chu-"+Guid.NewGuid().ToString("N")+".previous");
            ProductFileProof prepared=null;
            try
            {
                using(var parents=new AppUninstall.ProductParentPins(target))
                {
                    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                    {
                        AppUninstall.RecoveryDirectoryPin.VerifyFinalPath(temporary,output.SafeFileHandle);
                        write(output);output.Flush(true);output.Position=0;
                        prepared=new ProductFileProof{identity=AppUninstall.RecoveryDirectoryPin.ProductFileIdentity(output),hash=HashStream(output)};
                    }
                    if(validate!=null)validate();
                    if(recordCandidate!=null)recordCandidate(prepared);
                    if(prepared.hash!=expected||!SameProductFile(CaptureProductFile(temporary),prepared))
                        throw new IOException("업데이트 임시 파일 확인값이 다릅니다.");
                    if(!SameProductFile(CaptureProductFile(target),previous))
                        throw new IOException("업데이트 대상 파일이 준비 중 변경되었습니다.");
                    parents.Verify();
                    string volumeRoot=Path.GetPathRoot(Path.GetFullPath(target));
                    if(volumeRoot.Length==3&&String.Equals(new DriveInfo(volumeRoot).DriveFormat,"exFAT",StringComparison.OrdinalIgnoreCase))
                    {
                        string savedId;
                        string liveId=AppUninstall.RecoveryDirectoryPin.PublishExFat(temporary,target,displaced,prepared,previous,recordCandidate,out savedId);
                        RequireCurrentFile(target,expected,liveId);
                        if(previous!=null)
                        {
                            var saved=CaptureProductFile(displaced);
                            if(saved==null||saved.hash!=previous.hash||saved.identity!=savedId)throw new IOException("기존 설치 파일의 백업이 변경되었습니다.");
                            try{AppUninstall.RecoveryDirectoryPin.DeleteExactProductFile(displaced,saved.hash,saved.identity);}
                            catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                        return liveId;
                    }
                    if(previous==null)AppUninstall.RecoveryDirectoryPin.MoveExactProductFile(temporary,target,prepared.hash,prepared.identity);
                    else
                    {
                        if(CaptureProductFile(displaced)!=null)throw new IOException("업데이트 복구 위치가 이미 존재합니다.");
                        // Preserve the actual displaced object even if a writer
                        // races the last predecessor check. Never discard it
                        // until both physical identities have been verified.
                        File.Replace(temporary,target,displaced);
                    }
                    var published=CaptureProductFile(target);
                    if(!SameProductFile(published,prepared,true))
                        throw new IOException("업데이트 게시 파일의 식별 정보가 다릅니다. 복구 자료를 보존합니다.");
                    if(previous!=null)
                    {
                        var old=CaptureProductFile(displaced);
                        if(!SameProductFile(old,previous,true))
                            throw new IOException("업데이트 이전 파일이 변경되었습니다. 실제 이전 파일을 보존합니다.");
                        try{AppUninstall.RecoveryDirectoryPin.DeleteExactProductFile(displaced,old.hash,old.identity);}
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                    return published.identity;
                }
            }
            finally
            {
                // A GUID pathname alone does not authorize cleanup.
                try{if(prepared!=null&&File.Exists(temporary))
                    AppUninstall.RecoveryDirectoryPin.DeleteExactProductFile(temporary,prepared.hash,prepared.identity);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        public static void Download(AppRelease release, string zip)
        {
            release=Authenticate(release);
            using (var response = Response(release.url))
            using (var input = response.GetResponseStream())
            using (var output = new FileStream(zip, FileMode.CreateNew)) CopyBounded(input, output, release.size);
            Verify(release, zip);
        }
        public static void Verify(AppRelease release, string zip)
        {
            release=Authenticate(release);
            VerifyAuthenticatedPackage(release,zip);
        }
        static void VerifyAuthenticatedPackage(AppRelease release,string zip)
        {
            RejectReparsePath(zip);
            using (var file = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
                VerifyOpenPackage(release, file);
        }
        static void VerifyOpenPackage(AppRelease release, Stream file)
        {
            if (file.Length != release.size)
                throw new InvalidDataException("앱 업데이트 파일의 무결성 검증에 실패했습니다. 설치하지 않습니다.");
            file.Position = 0;
            using (var hash = SHA256.Create())
                if (!String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", ""),
                    release.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("앱 업데이트 파일의 무결성 검증에 실패했습니다. 설치하지 않습니다.");
            file.Position = 0;
        }
        public static Dictionary<string,string> Extract(AppRelease release, string zip, string directory)
        {
            return ExtractAuthenticatedPackage(Authenticate(release),zip,directory);
        }
        static Dictionary<string,string> ExtractAuthenticatedPackage(AppRelease release,string zip,string directory)
        {
            RejectReparsePath(zip);
            directory = Path.GetFullPath(directory);
            RejectReparsePath(directory);
            if (Directory.Exists(directory) || File.Exists(directory))
                throw new IOException("새 업데이트 준비 폴더가 필요합니다.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total = 0;
            var authenticatedHashes = new Dictionary<string,string>(StringComparer.Ordinal);
            // Verify and extract from the same open file handle. A separate
            // path reopen would leave a window for a different package.
            using (var file = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                VerifyOpenPackage(release, file);
                using (var archive = new ZipArchive(file, ZipArchiveMode.Read, true))
                {
                foreach (var entry in archive.Entries)
                {
                    string name = entry.FullName;
                    if (!InstallFiles.Contains(name, StringComparer.Ordinal) || !names.Add(name) || entry.Length <= 0 ||
                        (total += entry.Length) > 250 * 1024 * 1024)
                        throw new InvalidDataException("앱 업데이트 ZIP에 허용되지 않은 파일이 있습니다: " + name);
                }
                if (names.Count != InstallFiles.Length) throw new InvalidDataException("앱 업데이트 ZIP의 필수 파일이 부족합니다.");
                foreach (var entry in archive.Entries)
                {
                    string path = Path.Combine(directory, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    // Bind the installed bytes to the authenticated archive,
                    // never to a later reading of the writable staging folder.
                    RejectReparsePath(path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var input = entry.Open())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        authenticatedHashes.Add(entry.FullName,CopyAndHashExact(input,output,entry.Length));
                    if(Hash(path)!=authenticatedHashes[entry.FullName])
                        throw new InvalidDataException("인증된 업데이트 압축 항목과 준비 파일이 일치하지 않습니다: "+entry.FullName);
                }
                }
            }
            var actual = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(directory, "CampaignHangar.exe")).FileVersion;
            if (new Version(actual) != new Version(release.version))
                throw new InvalidDataException("다운로드한 앱 버전과 배포 정보가 다릅니다.");
            string product = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(directory, "CampaignHangar.exe")).ProductName;
            if (product != "CampaignHangar." + AppChannel.Id)
                throw new InvalidDataException("다운로드한 앱의 개발판·배포판 구분이 다릅니다.");
            return authenticatedHashes;
        }
        public static void Replace(string source, string target, string backup
            , Action<string> commit = null
            , Action<string,Dictionary<string,string>,Dictionary<string,string>> prepare = null
            , IDictionary<string,string> authenticatedHashes = null
            , Action<string,Dictionary<string,string>,Dictionary<string,string>,Dictionary<string,string>,Dictionary<string,string>> prepareProof = null
            , Action<string,string,string> recordCandidate = null
            )
        {
            target = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);
            source = Path.GetFullPath(source);
            backup = Path.GetFullPath(backup);
            if (target == Path.GetPathRoot(target).TrimEnd(Path.DirectorySeparatorChar) ||
                !File.Exists(Path.Combine(target, "CampaignHangar.exe")) || Directory.Exists(backup) || File.Exists(backup))
                throw new InvalidDataException("앱 설치 위치 또는 백업 위치를 확인하세요.");
            RejectReparsePath(backup);
            var authenticated = authenticatedHashes==null?null:
                new Dictionary<string,string>(authenticatedHashes,StringComparer.Ordinal);
            bool persistent=prepare!=null||prepareProof!=null;
            if(prepare!=null&&prepareProof!=null)throw new InvalidDataException("중복 업데이트 복구 준비 요청입니다.");
#if !DEVELOPMENT
            if(authenticated==null)throw new InvalidDataException("인증된 업데이트 파일 확인값이 없습니다.");
#endif
            if(authenticated!=null&&(authenticated.Count!=InstallFiles.Length||
                InstallFiles.Any(n=>!authenticated.ContainsKey(n)||authenticated[n]==null||
                    !System.Text.RegularExpressions.Regex.IsMatch(authenticated[n],"^[a-f0-9]{64}$"))))
                throw new InvalidDataException("인증된 업데이트 파일 목록이 일치하지 않습니다.");
            foreach (var name in InstallFiles)
            {
                string input = Path.Combine(source, name);
                RejectReparsePath(input);
                if (!File.Exists(input)) throw new FileNotFoundException("업데이트 파일이 없습니다.", name);
                if(authenticated!=null&&Hash(input)!=authenticated[name])
                    throw new InvalidDataException("인증된 업데이트 파일이 준비 이후 변경되었습니다: "+name);
                string path = Path.Combine(target, name);
                RejectReparsePath(path);
            }
            Directory.CreateDirectory(backup);
            var changed = new List<string>();
            var oldHashes = new Dictionary<string,string>(StringComparer.Ordinal);
            var newHashes = new Dictionary<string,string>(StringComparer.Ordinal);
            var oldIdentities=new Dictionary<string,string>(StringComparer.Ordinal);
            var newIdentities=new Dictionary<string,string>(StringComparer.Ordinal);
            var backupIdentities=new Dictionary<string,string>(StringComparer.Ordinal);
            // Complete the backup before changing any installed file.
            foreach (var name in InstallFiles)
            {
                string old = Path.Combine(target, name), saved = Path.Combine(backup, name);
                RejectReparsePath(saved);
                newHashes.Add(name, authenticated==null?Hash(Path.Combine(source,name)):authenticated[name]);
                if (!File.Exists(old)) continue;
                var proof=authenticated!=null||persistent?CaptureProductFile(old):null;
                string expected = proof==null?Hash(old):proof.hash;
                Directory.CreateDirectory(Path.GetDirectoryName(saved));
                if(proof!=null)
                    backupIdentities.Add(name,CopyVerifiedNewFile(old,saved,expected,proof.identity));
                else File.Copy(old,saved,false);
                if (!String.Equals(Hash(saved),expected,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("업데이트 이전 파일의 백업 확인값이 일치하지 않습니다.");
                oldHashes.Add(name,expected);
                if(proof!=null)
                {
                    RequireCurrentFile(old,expected,proof.identity);
                    oldIdentities.Add(name,proof.identity);
                }
            }
            if(prepare!=null)prepare(backup,oldHashes,newHashes);
            if(prepareProof!=null)prepareProof(backup,oldHashes,newHashes,oldIdentities,backupIdentities);
            try
            {
                foreach (var name in InstallFiles)
                {
                    string path = Path.Combine(target, name); Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string old;
                    oldHashes.TryGetValue(name,out old);
                    string oldIdentity;
                    oldIdentities.TryGetValue(name,out oldIdentity);
                    if(persistent||authenticated!=null)
                    {
                        RequireCurrentFile(path,old,oldIdentity);
                        if(authenticated!=null&&old==newHashes[name])
                        {
                            newIdentities.Add(name,oldIdentity);
                            continue;
                        }
                    }
                    changed.Add(name);
                    if(persistent||authenticated!=null)
                        newIdentities.Add(name,ReplaceVerifiedFile(Path.Combine(source,name),path,newHashes[name],true,old,oldIdentity,
                            recordCandidate:recordCandidate==null?null:(Action<ProductFileProof>)(proof=>recordCandidate(name,proof.hash,proof.identity))));
                    else File.Copy(Path.Combine(source, name), path, true);
                }
                foreach (var name in InstallFiles)
                {
                    string identity;
                    if(newIdentities.TryGetValue(name,out identity))
                        RequireCurrentFile(Path.Combine(target,name),newHashes[name],identity);
                    else if (!String.Equals(Hash(Path.Combine(target,name)),newHashes[name],StringComparison.OrdinalIgnoreCase))
                        throw new IOException("업데이트 후 설치 파일 확인값이 일치하지 않습니다.");
                }
                // Installation metadata is part of the replacement transaction,
                // not a separate operation after rollback protection has ended.
                if (commit != null) commit(backup);
            }
            catch (Exception failure)
            {
                // Persistent mode has a validated, full-state recovery
                // transaction. Do not perform an independent partial rollback
                // that might overwrite a third-party change.
                if(persistent)throw;
                var errors = new List<Exception>();
                foreach (var name in changed.AsEnumerable().Reverse())
                {
                    try
                    {
                        string saved = Path.Combine(backup, name), path = Path.Combine(target, name);
                        RejectReparsePath(saved); RejectReparsePath(path);
                        string expected;
                        oldHashes.TryGetValue(name,out expected);
                        if(authenticated!=null)
                        {
                            // Refuse independent changes, even during rollback.
                            if(Directory.Exists(path))throw new IOException("업데이트 복구 대상이 변경되었습니다: "+name);
                            string current=File.Exists(path)?Hash(path):null;
                            if(current==expected)continue;
                            string identity;
                            if(!newIdentities.TryGetValue(name,out identity))
                                throw new IOException("설치 파일의 게시 증거가 없어 자동 복구하지 않습니다.");
                            RequireCurrentFile(path,newHashes[name],identity);
                            if(expected==null)AppUninstall.RecoveryDirectoryPin.DeleteExactProductFile(path,newHashes[name],identity);
                            else ReplaceVerifiedFile(saved,path,expected,true,newHashes[name],identity,expectedSourceIdentity:backupIdentities[name]);
                            RequireCurrentFile(path,expected);
                            continue;
                        }
                        if (oldHashes.TryGetValue(name,out expected))
                        {
                            if (!File.Exists(saved) || !String.Equals(Hash(saved),expected,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("업데이트 복구 백업 확인값이 일치하지 않습니다: "+name);
                            // File.Copy can fail before modifying a locked target.
                            // Do not try to overwrite an already byte-identical
                            // original or report that unchanged file as unrestored.
                            bool alreadyRestored = false;
                            try
                            {
                                alreadyRestored = File.Exists(path) &&
                                    new FileInfo(path).Length == new FileInfo(saved).Length &&
                                    String.Equals(Hash(saved), Hash(path), StringComparison.OrdinalIgnoreCase);
                            }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                            if (!alreadyRestored)
                            {
                                if(prepare!=null)ReplaceVerifiedFile(saved,path,expected);
                                else File.Copy(saved, path, true);
                            }
                            if (!String.Equals(Hash(path),expected,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("업데이트 이전 파일 복구 확인값이 일치하지 않습니다: "+name);
                        }
                        else if (File.Exists(path)) File.Delete(path);
                    }
                    catch (Exception error) { errors.Add(error); }
                }
                if (errors.Count != 0)
                {
                    errors.Insert(0, failure);
                    throw new AggregateException("업데이트 실패 후 일부 파일 복구가 실패했습니다. 백업을 보존합니다.", errors);
                }
                throw;
            }
        }
    }
}
