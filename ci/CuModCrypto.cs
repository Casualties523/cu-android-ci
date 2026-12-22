// CuModCrypto.cs —— 模组签名验证（RSA-2048 / PKCS#1 v1.5 / SHA-256）
// 这份文件同时被 Unity 工程和 modsys/verify_cli 的 dotnet 测试工程编译，
// 保证「本地验签通过」与「游戏内验签通过」是同一套代码。
//
// 为什么不用 System.Security.Cryptography.RSA：
//   安卓包是 IL2CPP 后端，运行库没有托管 RSA 实现 —— RSACryptoServiceProvider
//   依赖 Mono 原生 crypto 库，RSA.Create() 会抛 PlatformNotSupportedException。
//   之前的版本就是这样，本地 45 项测试全过、到手机上 mods 3 ok=0 bad=3。
//   现在改成纯托管：用 BigInteger 自己算 m = s^e mod n，再比对 PKCS#1 填充和摘要。
//   SHA-256 也自带一份（不依赖 BCL 的 crypto 实现），彻底摆脱平台差异。
using System;
using System.Numerics;

public static class CuModCrypto
{
    // 公钥：由 modsys/tools/sign_mod.py --emit-key 生成
    public const string PubModulusB64 = "uOofnVD8WIsNV0b67IjeKYNvYf+vZsjlS0xDiS5ahIO8l9DzFsOE1pJqcSN5l4v/OYPCcJXBXCYSQfLIXLPA22uIrh4eKqvmhbz4CyZ+9eaHRyVDTQEMOR0aepB8zBv8fcpUC3mzCPLfrKo1TGRJbusYeRrIftvUvXJGD+N+bTQGX4sSMekMAr6YywNr8CfzOkOh01OqXKGdxCyMGrpsAzsopTzBxz9JGf0FmsBre6tlEuAo8pbFTYGEaLyRTdiOwA47kI9msPssGr5Djn38t7rrDtS6KCZgpPHi6O3LUSmz7/91CXQXBv2XpjJgJcumR+NHhQhQJ0v5MAP151V12Q==";
    public const string PubExponentB64 = "AQAB";

    public static string LastError = "";

    // SHA-256 的 DigestInfo 前缀（RFC 8017 A.2.4）
    private static readonly byte[] DigestInfoSha256 = new byte[]
    {
        0x30, 0x31, 0x30, 0x0d, 0x06, 0x09, 0x60, 0x86, 0x48, 0x01,
        0x65, 0x03, 0x04, 0x02, 0x01, 0x05, 0x00, 0x04, 0x20
    };

    private static bool _keyReady;
    private static BigInteger _n;
    private static BigInteger _e;
    private static int _k = 256; // 模长（字节）

    private static void EnsureKey()
    {
        if (_keyReady) return;
        byte[] mod = Convert.FromBase64String(PubModulusB64);
        byte[] exp = Convert.FromBase64String(PubExponentB64);
        _k = mod.Length;
        _n = new BigInteger(Reverse(mod), isUnsigned: true);
        _e = new BigInteger(exp, isUnsigned: true);
        _keyReady = true;
    }

    private static byte[] Reverse(byte[] src)
    {
        byte[] r = new byte[src.Length];
        for (int i = 0; i < src.Length; i++) r[i] = src[src.Length - 1 - i];
        return r;
    }

    /// <summary>验签：data 原样字节，signature 原始字节（PKCS#1 v1.5, SHA-256）。</summary>
    public static bool Verify(byte[] data, byte[] signature)
    {
        LastError = "";
        if (data == null || signature == null || signature.Length == 0) { LastError = "empty"; return false; }
        try
        {
            EnsureKey();
            if (signature.Length != _k) { LastError = "siglen=" + signature.Length + " expect=" + _k; return false; }

            BigInteger s = new BigInteger(Reverse(signature), isUnsigned: true);
            if (s >= _n) { LastError = "s>=n"; return false; }

            BigInteger m = BigInteger.ModPow(s, _e, _n);

            // m 转回 k 字节大端（去掉 ToByteArray 可能带的符号零）
            byte[] raw = m.ToByteArray();           // little-endian
            byte[] em = new byte[_k];               // big-endian
            for (int i = 0; i < _k; i++) em[_k - 1 - i] = (i < raw.Length) ? raw[i] : (byte)0;

            // EM = 0x00 || 0x01 || PS(0xFF...) || 0x00 || DigestInfo || H
            if (em[0] != 0x00 || em[1] != 0x01) { LastError = "hdr"; return false; }
            int idx = 2;
            while (idx < em.Length && em[idx] == 0xFF) idx++;
            if (idx - 2 < 8) { LastError = "pad_short"; return false; }
            if (idx >= em.Length || em[idx] != 0x00) { LastError = "pad_sep"; return false; }
            idx++;

            int need = DigestInfoSha256.Length + 32;
            if (em.Length - idx != need) { LastError = "tlen=" + (em.Length - idx); return false; }
            for (int i = 0; i < DigestInfoSha256.Length; i++)
                if (em[idx + i] != DigestInfoSha256[i]) { LastError = "oid"; return false; }

            byte[] hash = Sha256(data);
            for (int i = 0; i < 32; i++)
                if (em[idx + DigestInfoSha256.Length + i] != hash[i]) { LastError = "hash_mismatch"; return false; }

            return true;
        }
        catch (Exception e)
        {
            LastError = e.GetType().Name + ": " + e.Message;
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 纯托管 SHA-256（FIPS 180-4）
    // ------------------------------------------------------------------
    private static readonly uint[] K =
    {
        0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
        0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
        0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
        0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
        0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
        0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
        0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
        0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2
    };

    public static byte[] Sha256(byte[] data)
    {
        if (data == null) data = new byte[0];
        uint h0 = 0x6a09e667, h1 = 0xbb67ae85, h2 = 0x3c6ef372, h3 = 0xa54ff53a;
        uint h4 = 0x510e527f, h5 = 0x9b05688c, h6 = 0x1f83d9ab, h7 = 0x5be0cd19;

        int len = data.Length;
        long bitLen = (long)len * 8L;
        int total = ((len + 9 + 63) / 64) * 64;
        byte[] buf = new byte[total];
        Array.Copy(data, buf, len);
        buf[len] = 0x80;
        for (int i = 0; i < 8; i++) buf[total - 1 - i] = (byte)(bitLen >> (8 * i));

        uint[] w = new uint[64];
        for (int off = 0; off < total; off += 64)
        {
            for (int i = 0; i < 16; i++)
            {
                int p = off + i * 4;
                w[i] = ((uint)buf[p] << 24) | ((uint)buf[p + 1] << 16) | ((uint)buf[p + 2] << 8) | buf[p + 3];
            }
            for (int i = 16; i < 64; i++)
            {
                uint s0 = Ror(w[i - 15], 7) ^ Ror(w[i - 15], 18) ^ (w[i - 15] >> 3);
                uint s1 = Ror(w[i - 2], 17) ^ Ror(w[i - 2], 19) ^ (w[i - 2] >> 10);
                w[i] = w[i - 16] + s0 + w[i - 7] + s1;
            }

            uint a = h0, b = h1, c = h2, d = h3, e = h4, f = h5, g = h6, h = h7;
            for (int i = 0; i < 64; i++)
            {
                uint S1 = Ror(e, 6) ^ Ror(e, 11) ^ Ror(e, 25);
                uint ch = (e & f) ^ (~e & g);
                uint t1 = h + S1 + ch + K[i] + w[i];
                uint S0 = Ror(a, 2) ^ Ror(a, 13) ^ Ror(a, 22);
                uint maj = (a & b) ^ (a & c) ^ (b & c);
                uint t2 = S0 + maj;
                h = g; g = f; f = e; e = d + t1;
                d = c; c = b; b = a; a = t1 + t2;
            }
            h0 += a; h1 += b; h2 += c; h3 += d;
            h4 += e; h5 += f; h6 += g; h7 += h;
        }

        byte[] outb = new byte[32];
        uint[] hs = new uint[] { h0, h1, h2, h3, h4, h5, h6, h7 };
        for (int i = 0; i < 8; i++)
        {
            outb[i * 4] = (byte)(hs[i] >> 24);
            outb[i * 4 + 1] = (byte)(hs[i] >> 16);
            outb[i * 4 + 2] = (byte)(hs[i] >> 8);
            outb[i * 4 + 3] = (byte)hs[i];
        }
        return outb;
    }

    public static string Sha256Hex(byte[] data)
    {
        byte[] h = Sha256(data);
        char[] c = new char[64];
        const string hex = "0123456789abcdef";
        for (int i = 0; i < 32; i++)
        {
            c[i * 2] = hex[h[i] >> 4];
            c[i * 2 + 1] = hex[h[i] & 0xF];
        }
        return new string(c);
    }

    private static uint Ror(uint x, int n) { return (x >> n) | (x << (32 - n)); }
}
