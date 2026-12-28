using System;

namespace WpadManager.Core.Simulate
{
    // Turns a typed address into what a browser passes to FindProxyForURL.
    public static class WebAddress
    {
        // "WWW.example.com" -> "http://www.example.com/"
        public static string Normalize(string typed)
        {
            string s = (typed ?? "").Trim();
            if (s.Length == 0) return "";
            if (s.IndexOf("://", StringComparison.Ordinal) < 0) s = "http://" + s;
            int start = s.IndexOf("://", StringComparison.Ordinal) + 3;
            int cut = s.IndexOfAny(new char[] { '/', '?', '#' }, start);
            string site = (cut < 0 ? s : s.Substring(0, cut)).ToLowerInvariant();
            if (cut < 0) return site + "/";
            return site + (s[cut] == '/' ? "" : "/") + s.Substring(cut);
        }

        // "http://u@www.example.com:8080/p" -> "www.example.com"
        public static string HostOf(string url)
        {
            string s = (url ?? "").Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            int cut = s.IndexOfAny(new char[] { '/', '?', '#' });
            if (cut >= 0) s = s.Substring(0, cut);
            int at = s.LastIndexOf('@');
            if (at >= 0) s = s.Substring(at + 1);
            int colon = s.IndexOf(':');
            if (colon >= 0) s = s.Substring(0, colon);
            return s.Trim();
        }
    }
}
