// CuModCrypto.cs —— 模组签名验证（RSA-2048 / PKCS#1 v1.5 / SHA-256）
// 这份文件同时被 Unity 工程和 modsys/verify_cli 的 dotnet 测试工程编译，
// 保证「本地验签通过」与「游戏内验签通过」是同一套代码。
using System;
using System.Security.Cryptography;

public static class CuModCrypto
{
    // 公钥：由 modsys/tools/sign_mod.py --emit-key 生成
    public const string PubModulusB64 = "uOofnVD8WIsNV0b67IjeKYNvYf+vZsjlS0xDiS5ahIO8l9DzFsOE1pJqcSN5l4v/OYPCcJXBXCYSQfLIXLPA22uIrh4eKqvmhbz4CyZ+9eaHRyVDTQEMOR0aepB8zBv8fcpUC3mzCPLfrKo1TGRJbusYeRrIftvUvXJGD+N+bTQGX4sSMekMAr6YywNr8CfzOkOh01OqXKGdxCyMGrpsAzsopTzBxz9JGf0FmsBre6tlEuAo8pbFTYGEaLyRTdiOwA47kI9msPssGr5Djn38t7rrDtS6KCZgpPHi6O3LUSmz7/91CXQXBv2XpjJgJcumR+NHhQhQJ0v5MAP151V12Q==";
    public const string PubExponentB64 = "AQAB";

    public static RSAParameters PublicParams()
    {
        RSAParameters p = default(RSAParameters);
        p.Modulus = Convert.FromBase64String(PubModulusB64);
        p.Exponent = Convert.FromBase64String(PubExponentB64);
        return p;
    }

    /// <summary>验签：data 原样字节，signature 原始字节（PKCS#1 v1.5, SHA-256）。</summary>
    public static bool Verify(byte[] data, byte[] signature)
    {
        if (data == null || signature == null || signature.Length == 0) return false;
        try
        {
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
            {
                rsa.ImportParameters(PublicParams());
                if (rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    return true;
            }
        }
        catch (Exception) { /* 某些平台不支持，退回 RSA.Create 再试一次 */ }

        try
        {
            using (RSA rsa = RSA.Create())
            {
                rsa.ImportParameters(PublicParams());
                return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }
        catch (Exception e)
        {
            LastError = e.GetType().Name + ": " + e.Message;
            return false;
        }
    }

    public static string LastError = "";
}
