using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace NecroStaffMod
{
    // Загрузчик: запускает самую новую подписанную версию мода и докачивает следующую.
    // Версии лежат в Managed/StaffMod/<версия>/ (core.dll и manifest.txt).
    public static class Loader
    {
        const string PublicKey = "<RSAKeyValue><Modulus>z320AaVtNw/Hd8BKXbAjLplmrWOoQr6HHm9d3b8tBd5eRr5XOl8ncQBxied9QkpWtpG+n+aeNsV3McqmqtXQN2rAkQPfNCKCxRt87BCt6f1KhNhTjfAREP9daL/HtCwrGQiT5Go2wSz9Fo1bBIACpWKDVNHOhzkQpzNQdtv35d8LXd5VK57pZvBlfll78wWHSiE3nKt1e6bmmiiKR5TlbcndQNrzC+NmWnbP0qhwpxKe6sI1Tc1THALiCDGxMSW/bxPkt9oeNzmAK06k2rNoAzeStcN1nzbr2GhdbryXKcmB9F6asertEQAJtpwUyiPhqldGmXYollr1AJe4FGCSUQ==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        public static string Root;
        public static Version Current = new Version(0, 0, 0);
        static bool started;

        // Единственный вызов, добавленный в игру (конец DataManager.Awake).
        public static void Boot()
        {
            if (started) return;
            started = true;
            try
            {
                Root = Path.Combine(Path.Combine(Application.dataPath, "Managed"), "StaffMod");
                GameObject host = new GameObject("NecroStaffMod");
                UnityEngine.Object.DontDestroyOnLoad(host);
                StartNewest(host);
                if (!File.Exists(Path.Combine(Root, "no-update.txt"))) host.AddComponent<Updater>();
            }
            catch (Exception e) { Debug.LogError("[StaffMod] start failed: " + e); }
        }

        static void StartNewest(GameObject host)
        {
            List<Version> versions = new List<Version>();
            foreach (string dir in Directory.GetDirectories(Root))
            {
                Version v = ParseVersion(Path.GetFileName(dir));
                if (v != null) versions.Add(v);
            }
            versions.Sort();
            versions.Reverse();
            foreach (Version v in versions)
            {
                try
                {
                    string dir = Path.Combine(Root, v.ToString());
                    byte[] core = File.ReadAllBytes(Path.Combine(dir, "core.dll"));
                    Manifest m = Manifest.Parse(File.ReadAllText(Path.Combine(dir, "manifest.txt")));
                    if (m == null || !m.Version.Equals(v) || !m.Matches(core))
                    {
                        Debug.LogError("[StaffMod] bad signature, skipped: " + v);
                        continue;
                    }
                    Assembly.Load(core).GetType("StaffModCore.Entry", true).GetMethod("Start")
                        .Invoke(null, new object[] { host });
                    Current = v;
                    Debug.Log("[StaffMod] started " + v);
                    RemoveOld(versions, v);
                    return;
                }
                catch (Exception e) { Debug.LogError("[StaffMod] version " + v + " failed: " + e); }
            }
            Debug.LogError("[StaffMod] no working version found");
        }

        // Оставляем рабочую версию и одну предыдущую про запас.
        static void RemoveOld(List<Version> newestFirst, Version current)
        {
            for (int i = newestFirst.IndexOf(current) + 2; i < newestFirst.Count; i++)
            {
                try
                {
                    string dir = Path.Combine(Root, newestFirst[i].ToString());
                    File.Delete(Path.Combine(dir, "core.dll"));
                    File.Delete(Path.Combine(dir, "manifest.txt"));
                    Directory.Delete(dir);
                }
                catch (Exception e) { Debug.Log("[StaffMod] cleanup: " + e.Message); }
            }
        }

        // Только вид 1.2.3: строка идёт и в имя папки, и в адрес.
        public static Version ParseVersion(string s)
        {
            string[] parts = s.Split('.');
            if (parts.Length != 3) return null;
            int[] n = new int[3];
            for (int i = 0; i < 3; i++)
                if (parts[i].Length > 5 || !int.TryParse(parts[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out n[i])) return null;
            Version v = new Version(n[0], n[1], n[2]);
            return v.ToString() == s ? v : null;
        }

        public static bool Signed(string text, string signature)
        {
            RSACryptoServiceProvider rsa = new RSACryptoServiceProvider();
            rsa.PersistKeyInCsp = false;
            rsa.FromXmlString(PublicKey);
            // Mono в игре не умеет RSA-SHA256. Подписан короткий текст, сам файл сверяется по SHA-256 из него.
            return rsa.VerifyData(Encoding.UTF8.GetBytes(text), "SHA1", Convert.FromBase64String(signature));
        }
    }

    // Три строки: версия, SHA-256 файла core.dll, подпись.
    public class Manifest
    {
        public Version Version;
        public string Hash;

        public static Manifest Parse(string text)
        {
            string[] lines = text.Replace("\r", "").Trim().Split('\n');
            if (lines.Length != 3) return null;
            Version v = Loader.ParseVersion(lines[0]);
            if (v == null) return null;
            if (!Loader.Signed("NecroStaffMod|" + lines[0] + "|" + lines[1], lines[2])) return null;
            return new Manifest { Version = v, Hash = lines[1] };
        }

        public bool Matches(byte[] core)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte b in new SHA256Managed().ComputeHash(core)) sb.Append(b.ToString("x2"));
            return sb.ToString() == Hash;
        }
    }

    public class Updater : MonoBehaviour
    {
        const string Url = "https://raw.githubusercontent.com/linygany1/necropolis-staff-mod/main/update/";
        const float Timeout = 30f;
        string message;
        float messageUntil;

        IEnumerator Start()
        {
            yield return new WaitForSeconds(3f);
            WWW www = new WWW(Url + "manifest.txt?t=" + DateTime.UtcNow.Ticks);
            float started = Time.realtimeSinceStartup;
            while (!www.isDone && Time.realtimeSinceStartup - started < Timeout) yield return null;
            string text = Text(www);
            if (text == null) yield break;

            Manifest m = null;
            try { m = Manifest.Parse(text); }
            catch (Exception e) { Debug.Log("[StaffMod] update manifest: " + e.Message); }
            if (m == null) { Debug.LogError("[StaffMod] update rejected: bad manifest"); yield break; }
            if (m.Version.CompareTo(Loader.Current) <= 0) { Debug.Log("[StaffMod] up to date"); yield break; }
            if (IsIntact(m)) yield break;

            www = new WWW(Url + "core-" + m.Version + ".dll");
            started = Time.realtimeSinceStartup;
            while (!www.isDone && Time.realtimeSinceStartup - started < Timeout) yield return null;
            if (Text(www) == null) yield break;
            if (!m.Matches(www.bytes)) { Debug.LogError("[StaffMod] update rejected: wrong file"); yield break; }
            try
            {
                Save(m.Version, www.bytes, text);
                Debug.Log("[StaffMod] update downloaded: " + m.Version);
                message = "Мод посохов обновлён до " + m.Version + ". Заработает после перезапуска игры.";
                messageUntil = Time.realtimeSinceStartup + 10f;
            }
            catch (Exception e) { Debug.LogError("[StaffMod] update not saved: " + e.Message); }
        }

        // Версия уже скачана целой (но не запустилась): повторно не качаем. Повреждённую качаем заново.
        static bool IsIntact(Manifest m)
        {
            try { return m.Matches(File.ReadAllBytes(Path.Combine(Path.Combine(Loader.Root, m.Version.ToString()), "core.dll"))); }
            catch (Exception) { return false; }
        }

        static string Text(WWW www)
        {
            if (!www.isDone) { Debug.Log("[StaffMod] update check: timeout"); return null; }
            if (!string.IsNullOrEmpty(www.error)) { Debug.Log("[StaffMod] update check: " + www.error); return null; }
            return www.text;
        }

        // Папка получает настоящее имя последней, поэтому обрыв записи не оставит битую версию.
        static void Save(Version version, byte[] core, string manifest)
        {
            string final = Path.Combine(Loader.Root, version.ToString());
            string temp = Path.Combine(Loader.Root, "download");
            Directory.CreateDirectory(temp);
            File.WriteAllBytes(Path.Combine(temp, "core.dll"), core);
            File.WriteAllText(Path.Combine(temp, "manifest.txt"), manifest);
            if (Directory.Exists(final)) Directory.Delete(final, true);
            Directory.Move(temp, final);
        }

        void OnGUI()
        {
            if (message == null || Time.realtimeSinceStartup > messageUntil) return;
            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = Mathf.Max(16, Screen.height / 45);
            style.normal.textColor = Color.white;
            GUI.Label(new Rect(0, Screen.height * 0.06f, Screen.width, style.fontSize * 2f), message, style);
        }
    }
}
