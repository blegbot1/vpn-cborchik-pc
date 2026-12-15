using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Cborchik
{
    /// <summary>
    /// Параметры Telegram лежат не в исходниках, а в зашифрованном ресурсе
    /// tg.sealed.bin. Ключ собирается из частей, которые генерирует build.ps1
    /// при сборке; в репозитории ни ключа, ни токена нет.
    /// </summary>
    internal static class Secrets
    {
        private const int MagicLen = 4;
        private const int IvLen = 16;
        private const int TagLen = 16;
        private const string ResourceName = "tg.sealed.bin";

        private static readonly object Gate = new object();
        private static bool _loaded;
        private static string _token = "";
        private static string _chat = "";

        public static bool Available()
        {
            EnsureLoaded();
            return _token.Length > 0 && _chat.Length > 0;
        }

        public static string Token()
        {
            EnsureLoaded();
            return _token;
        }

        public static string Chat()
        {
            EnsureLoaded();
            return _chat;
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                try { Load(); }
                catch (Exception) { _token = ""; _chat = ""; }
                _loaded = true;
            }
        }

        private static void Load()
        {
            _token = "";
            _chat = "";
            byte[] blob = ReadResource();
            if (blob == null) return;
            byte[] plain = Open(blob);
            if (plain == null) return;
            string text = Encoding.UTF8.GetString(plain);
            Array.Clear(plain, 0, plain.Length);
            int nl = text.IndexOf('\n');
            if (nl <= 0 || nl >= text.Length - 1) return;
            string token = text.Substring(0, nl).Trim();
            string chat = text.Substring(nl + 1).Trim();
            if (token.Length == 0 || chat.Length == 0) return;
            _token = token;
            _chat = chat;
        }

        private static byte[] ReadResource()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
            {
                if (s == null) return null;
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>формат: "CBG1" | IV(16) | AES-CBC-PKCS7 | HMAC-SHA256[0..16].</summary>
        private static byte[] Open(byte[] blob)
        {
            if (blob == null || blob.Length < MagicLen + IvLen + TagLen + 16) return null;
            if (blob[0] != (byte)'C' || blob[1] != (byte)'B' ||
                blob[2] != (byte)'G' || blob[3] != (byte)'1') return null;

            int bodyLen = blob.Length - TagLen;
            int cipherLen = bodyLen - MagicLen - IvLen;
            if (cipherLen <= 0 || (cipherLen & 15) != 0) return null;

            byte[] master = TgSealedKey.Key();
            if (master == null || master.Length != 32) return null;
            byte[] encKey = Derive(master, 1);
            byte[] macKey = Derive(master, 2);

            byte[] tag;
            using (HMACSHA256 h = new HMACSHA256(macKey))
            {
                tag = h.ComputeHash(blob, 0, bodyLen);
            }
            int diff = 0;
            for (int i = 0; i < TagLen; i++) diff |= tag[i] ^ blob[bodyLen + i];
            if (diff != 0) return null;

            byte[] iv = new byte[IvLen];
            Buffer.BlockCopy(blob, MagicLen, iv, 0, IvLen);
            byte[] cipher = new byte[cipherLen];
            Buffer.BlockCopy(blob, MagicLen + IvLen, cipher, 0, cipherLen);

            using (AesManaged aes = new AesManaged())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;
                using (ICryptoTransform dec = aes.CreateDecryptor())
                {
                    return dec.TransformFinalBlock(cipher, 0, cipher.Length);
                }
            }
        }

        private static byte[] Derive(byte[] master, byte label)
        {
            byte[] buf = new byte[master.Length + 1];
            Buffer.BlockCopy(master, 0, buf, 0, master.Length);
            buf[master.Length] = label;
            using (SHA256 sha = SHA256.Create())
            {
                return sha.ComputeHash(buf);
            }
        }
    }
}
