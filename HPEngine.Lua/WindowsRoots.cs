using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace HPEngine.Lua
{
    /// <summary>
    /// Windows installs many of the root certificates it trusts only when one is first needed, and does not while a check forbids downloads. This
    /// makes it do so, from Microsoft, for the root of one certificate. Whether the certificate is then good is for .NET's own check to say.
    /// </summary>
    static class WindowsRoots
    {
        const int MemoryStore = 2;
        const uint AddAlways = 4;
        /// <summary>No download from an address that a certificate names.</summary>
        internal const uint NoIssuerDownloads = 0x2000;
        const int MaxWaitMs = 5000;

        /// <summary>sent: what the server sent along. Nothing here throws for a certificate that is not good.</summary>
        public static void Add(X509Certificate2 certificate, X509Certificate2Collection sent) => Build(certificate, sent, NoIssuerDownloads);

        /// <summary>Whether Windows made a chain at all.</summary>
        internal static bool Build(X509Certificate2 certificate, X509Certificate2Collection sent, uint flags)
        {
            IntPtr store = CertOpenStore(MemoryStore, 0, IntPtr.Zero, 0, IntPtr.Zero), chain = IntPtr.Zero;
            try
            {
                foreach (var one in sent) CertAddCertificateContextToStore(store, one.Handle, AddAlways, IntPtr.Zero);
                var parameters = new ChainParameters { Size = (uint)Marshal.SizeOf<ChainParameters>(), UrlTimeoutMs = MaxWaitMs };
                return CertGetCertificateChain(IntPtr.Zero, certificate.Handle, IntPtr.Zero, store, ref parameters, flags, IntPtr.Zero, out chain);
            }
            finally
            {
                if (chain != IntPtr.Zero) CertFreeCertificateChain(chain);
                if (store != IntPtr.Zero) CertCloseStore(store, 0);
                GC.KeepAlive(certificate);
                GC.KeepAlive(sent);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Usages
        {
            public uint Count;
            public IntPtr Identifiers;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct UsageMatch
        {
            public uint Type;
            public Usages Usages;
        }

        /// <summary>CERT_CHAIN_PARA with its extra fields. What is not set asks for nothing.</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct ChainParameters
        {
            public uint Size;
            public UsageMatch Usage, Policy;
            public uint UrlTimeoutMs;
            public int CheckFreshness;
            public uint Freshness;
            public IntPtr CacheResync, StrongSign;
            public uint StrongSignFlags;
        }

        [DllImport("crypt32.dll", SetLastError = true)] static extern IntPtr CertOpenStore(nint provider, uint encoding, IntPtr crypt, uint flags, IntPtr parameter);
        [DllImport("crypt32.dll", SetLastError = true)] static extern bool CertAddCertificateContextToStore(IntPtr store, IntPtr certificate, uint disposition, IntPtr added);
        [DllImport("crypt32.dll", SetLastError = true)] static extern bool CertCloseStore(IntPtr store, uint flags);
        [DllImport("crypt32.dll", SetLastError = true)] static extern void CertFreeCertificateChain(IntPtr chain);
        [DllImport("crypt32.dll", SetLastError = true)]
        static extern bool CertGetCertificateChain(IntPtr engine, IntPtr certificate, IntPtr time, IntPtr store, ref ChainParameters parameters, uint flags, IntPtr reserved, out IntPtr chain);
    }
}
