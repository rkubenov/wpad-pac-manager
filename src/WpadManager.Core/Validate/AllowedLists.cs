using System;
using System.Collections.Generic;
using System.IO;
using JsonLib = WpadManager.Core.Json.Json;  // class, not the sibling namespace
using WpadManager.Core.Model;
using WpadManager.Core.Storage;

namespace WpadManager.Core.Validate
{
    // The domains and proxies an organization has approved. An empty list switches its check off.
    // Kept in wpad-allowed.json next to the exe, so the window and the command line use the same.
    public class AllowedLists
    {
        // Filled by AddDomain and AddProxy only.
        public readonly List<string> Domains = new List<string>();   // "example.com" also covers its subdomains
        public readonly List<string> Proxies = new List<string>();   // "host:port", or "host" for any port
        private readonly HashSet<string> _domains = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _proxies = new HashSet<string>(StringComparer.Ordinal);

        // Why the file could not be used. The check then fails instead of allowing everything.
        private string _problem;
        public string Problem { get { return _problem; } }

        public bool IsEmpty { get { return _problem == null && Domains.Count == 0 && Proxies.Count == 0; } }

        public static string DefaultPath()
        {
            return Path.Combine(Path.GetDirectoryName(RuleStore.WorkspacePath()), "wpad-allowed.json");
        }

        // No file = nothing to check. A file that exists must be right: a misspelled name in it
        // would otherwise switch a check off unnoticed.
        public static AllowedLists Load(string path)
        {
            AllowedLists lists = new AllowedLists();
            try
            {
                if (!File.Exists(path)) return lists;
                Dictionary<string, object> file = JsonLib.Parse(TextFile.Read(path)) as Dictionary<string, object>;
                if (file == null) throw new FormatException("it must hold { \"Domains\": [...], \"Proxies\": [...] }");
                foreach (KeyValuePair<string, object> kv in file)
                {
                    if (kv.Key != "Domains" && kv.Key != "Proxies") throw new FormatException("unknown name \"" + kv.Key + "\"");
                    List<object> items = kv.Value as List<object>;
                    if (items == null) throw new FormatException("\"" + kv.Key + "\" must be a list");
                    foreach (object item in items)
                    {
                        string text = item as string;
                        if (text == null) throw new FormatException("\"" + kv.Key + "\" must hold only text");
                        string why = kv.Key == "Domains" ? lists.AddDomain(text) : lists.AddProxy(text);
                        if (why != null) throw new FormatException("\"" + text + "\": " + why);
                    }
                }
            }
            catch (Exception ex)
            {
                lists = new AllowedLists();
                lists._problem = "The list of allowed domains and proxies cannot be used (" + path + "): " + ex.Message;
            }
            return lists;
        }

        public void Save(string path)
        {
            Dictionary<string, object> file = new Dictionary<string, object>();
            file["Domains"] = Domains;
            file["Proxies"] = Proxies;
            TextFile.Write(path, JsonLib.Stringify(file, true));
        }

        // Both return null, or why the text is not a valid entry.
        public string AddDomain(string text)
        {
            string entry = text.Trim().ToLowerInvariant();
            if (entry.Length == 0) return null;
            if (HasSpace(entry)) return "one entry per line, without spaces";
            string name = entry.StartsWith("*.", StringComparison.Ordinal) ? entry.Substring(2) : entry;
            name = name.Trim('.');
            if (name.IndexOf('*') >= 0 || name.IndexOf('?') >= 0) name = entry;   // a pattern, compared as it is
            else if (IsAddress(name)) return "IP addresses are not checked, list only domains";
            else if (!IsName(name)) return "write only the domain, such as example.com";
            if (_domains.Add(name)) Domains.Add(name);
            return null;
        }

        public string AddProxy(string text)
        {
            string entry = text.Trim();
            if (entry.Length == 0) return null;
            if (HasSpace(entry))
            {
                // "PROXY host:port", as it is written in a rule
                ProxyEntry e = ActionText.Parse(entry)[0];
                if (entry.IndexOf(';') >= 0 || string.IsNullOrEmpty(e.Host) || HasSpace(e.Host))
                    return "one entry per line, such as proxy.example.com:3128";
                entry = ProxyName(e);
            }
            else entry = ProxyName(ActionText.Parse("PROXY " + entry)[0]);
            ProxyEntry p = ActionText.Parse("PROXY " + entry)[0];
            bool v6 = p.Host.StartsWith("[", StringComparison.Ordinal) && p.Host.EndsWith("]", StringComparison.Ordinal);
            if (p.Port < 0 || p.Port > 65535 || (!v6 && !IsName(p.Host))) return "write host:port, such as proxy.example.com:3128";
            if (_proxies.Add(entry)) Proxies.Add(entry);
            return null;
        }

        // Adds what a file names and the lists do not have yet. What is not a valid entry (a
        // mistake in the file) is left out.
        public void AddFrom(AllowedCheck file)
        {
            foreach (AllowedCheck.Item d in file.Domains)
                if (!AllowsDomain(d.Text) && AddDomain(DomainIn(d.Text) ?? d.Text) != null) AddDomain(d.Text);
            foreach (AllowedCheck.Item p in file.Proxies)
                if (!AllowsProxy(ActionText.Parse(p.Text)[0])) AddProxy(p.Text);
        }

        public bool AllowsProxy(ProxyEntry e)
        {
            string name = ProxyName(e);
            return _proxies.Contains(name) || _proxies.Contains(ProxyHost(e));
        }

        // written: as it is in the file, such as ".example.com", "*.example.com" or
        // "http://www.example.com/*".
        public bool AllowsDomain(string written)
        {
            string text = written.Trim().ToLowerInvariant();
            if (_domains.Contains(text)) return true;
            string name = DomainIn(text);
            if (name == null) return false;
            while (true)
            {
                if (_domains.Contains(name)) return true;
                int dot = name.IndexOf('.');
                if (dot < 0) return false;
                name = name.Substring(dot + 1);
            }
        }

        internal static string ProxyName(ProxyEntry e)
        {
            return ProxyHost(e) + (e.Port != 0 ? ":" + e.Port : "");
        }

        private static string ProxyHost(ProxyEntry e)
        {
            string host = (e.Host ?? "").ToLowerInvariant();
            return host.EndsWith(".", StringComparison.Ordinal) ? host.Substring(0, host.Length - 1) : host;
        }

        // The domain that a host name, a host pattern or a URL pattern is about, or null when it
        // names none ("*", "*ads*", "www.example.*", "*example.com").
        internal static string DomainIn(string written)
        {
            string host = HostPart(written.Trim().ToLowerInvariant());
            int wild = host.LastIndexOfAny(new char[] { '*', '?' });
            string rest = host.Substring(wild + 1);
            if (wild >= 0 && !rest.StartsWith(".", StringComparison.Ordinal)) return null;   // *example.com is also evilexample.com
            string name = rest.Trim('.');
            return IsName(name) ? name : null;
        }

        // "10.1.2.3", "10.1.*", "http://10.1.2.3/x", "[::1]"
        internal static bool IsAddressPattern(string written)
        {
            string host = HostPart(written.Trim());
            if (host.StartsWith("[", StringComparison.Ordinal)) return true;
            if (host.Length == 0 || host[0] < '0' || host[0] > '9' || host.IndexOf('.') < 0) return false;
            foreach (char c in host) if ((c < '0' || c > '9') && c != '.' && c != '*' && c != '?') return false;
            return true;
        }

        private static string HostPart(string s)
        {
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            for (int i = 0; i < scheme; i++)
                if (!char.IsLetter(s[i]) && s[i] != '*' && s[i] != '?') return s;   // "://" further on, in a query
            if (scheme >= 0) s = s.Substring(scheme + 3);
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            if (s.StartsWith("[", StringComparison.Ordinal) || s.IndexOf('@') >= 0) return s;   // user:password@host
            int colon = s.IndexOf(':');
            return colon >= 0 ? s.Substring(0, colon) : s;
        }

        private static bool IsAddress(string s)
        {
            byte[] ignore;
            return s.IndexOf(':') >= 0 && s.IndexOf('/') < 0 && s.IndexOf("::", StringComparison.Ordinal) >= 0 || Validator.TryParseIPv4(s, out ignore);
        }

        internal static bool IsName(string s)
        {
            if (string.IsNullOrEmpty(s) || s[0] == '.' || s[s.Length - 1] == '.' || s.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            foreach (char c in s) if (!char.IsLetterOrDigit(c) && c != '-' && c != '_' && c != '.') return false;
            return true;
        }

        private static bool HasSpace(string s)
        {
            foreach (char c in s) if (char.IsWhiteSpace(c)) return true;
            return false;
        }
    }
}
