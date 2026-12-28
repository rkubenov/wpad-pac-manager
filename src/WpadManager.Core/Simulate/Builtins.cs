using System;
using WpadManager.Core.Model;

namespace WpadManager.Core.Simulate
{
    // The PAC helper functions, for one request. What needs live DNS, the client address (when
    // it is not given) or a clock is unknown, never guessed.
    //
    // Semantics follow the reference PAC helpers (Chrome / Firefox): the browser passes the
    // host in lower case and the URL with scheme and host lower-cased (path as is);
    // dnsDomainIs, localHostOrDomainIs and shExpMatch compare case-sensitively.
    internal sealed class Builtins
    {
        private readonly SimInput _input;
        public readonly string Host, Url;

        public Builtins(SimInput input)
        {
            _input = input;
            Host = input.Host != null ? input.Host.ToLowerInvariant() : "";
            Url = CanonicalUrl(input.Url);
        }

        // mayFail: set when the call throws if an unknown argument turns out to be null.
        public object Call(string name, object[] args, ref bool mayFail)
        {
            string a = Text(args, 0), b = Text(args, 1), c = Text(args, 2);
            byte[] ip, net, mask;
            switch (name)
            {
                case "isPlainHostName":
                    if (a == null) { mayFail = true; return JsUnknown.Any; }
                    return a.IndexOf('.') < 0;

                case "dnsDomainIs":
                    if (a == null || b == null) { mayFail = true; return JsUnknown.Any; }
                    return a.EndsWith(b, StringComparison.Ordinal);

                case "localHostOrDomainIs":
                    // host == hostdom, or host is the leading part of hostdom up to a dot
                    if (a == null || b == null) { mayFail = true; return JsUnknown.Any; }
                    return a == b || b.StartsWith(a + ".", StringComparison.Ordinal);

                case "dnsDomainLevels":
                    if (a == null) { mayFail = true; return JsUnknown.Any; }
                    return (double)(a.Split('.').Length - 1);

                case "shExpMatch":
                    if (a == null || b == null) return JsUnknown.Any;
                    // Browsers turn the pattern into a regular expression and leave these as they
                    // are, so what they mean (or whether the call fails) differs from the text.
                    if (b.IndexOfAny(new char[] { '(', ')', '[', ']', '{', '}', '|', '+', '^', '$', '\\' }) >= 0)
                    {
                        mayFail = true;
                        return JsUnknown.Any;
                    }
                    return Wildcard(a, b);

                case "isInNet":
                    ip = Resolve(a);
                    if (ip == null || !TryIp(b, out net) || !TryIp(c, out mask)) return JsUnknown.Any;
                    return (U(ip) & U(mask)) == (U(net) & U(mask));

                case "isInNetEx":
                {
                    ip = Resolve(a);
                    int slash = b != null ? b.IndexOf('/') : -1, prefix;
                    if (ip == null || slash < 0 || !TryIp(b.Substring(0, slash), out net) ||   // IPv6 is not supported here
                        !int.TryParse(b.Substring(slash + 1), out prefix) || prefix < 0 || prefix > 32) return JsUnknown.Any;
                    uint m = prefix == 0 ? 0u : (0xFFFFFFFFu << (32 - prefix));
                    return (U(ip) & m) == (U(net) & m);
                }

                case "isResolvable":
                case "isResolvableEx":
                    // An address (or a host whose address is given) resolves; a name needs live DNS.
                    if (TryIp(a, out ip)) return true;
                    if (a != null && a == Host && (_input.HostIp != null || _input.AssumeResolvable)) return true;
                    return JsUnknown.Any;

                case "dnsResolve":
                case "dnsResolveEx":
                    if (TryIp(a, out ip)) return a;
                    if (a != null && a == Host && _input.HostIp != null) return _input.HostIp.Trim();
                    return JsUnknown.Any;

                case "myIpAddress":
                case "myIpAddressEx":
                    return _input.MyIp != null ? (object)_input.MyIp.Trim() : JsUnknown.Any;

                case "weekdayRange":
                    return Weekday(args);

                case "alert":
                    return JsNothing.Undefined;

                default:
                    // Date and time ranges, sortIpAddressList, getClientVersion.
                    return JsUnknown.Any;
            }
        }

        private static string Text(object[] args, int i) { return i < args.Length ? args[i] as string : null; }

        private byte[] Resolve(string address)
        {
            byte[] ip;
            if (TryIp(address, out ip)) return ip;
            if (address != null && address == Host && TryIp(_input.HostIp, out ip)) return ip;
            return null;   // needs live DNS
        }

        private object Weekday(object[] args)
        {
            if (_input.Now == null) return JsUnknown.Any;
            DateTime now = _input.Now.Value;
            // an optional last "GMT" switches to UTC
            int count = args.Length;
            if (count > 0 && Text(args, count - 1) == "GMT") { now = now.ToUniversalTime(); count--; }
            int today = (int)now.DayOfWeek; // Sunday=0..Saturday=6
            int from = Day(Text(args, 0)), to = count > 1 ? Day(Text(args, 1)) : from;
            if (count < 1 || count > 2 || from < 0 || to < 0) return JsUnknown.Any;
            // inclusive, and may go past the end of the week
            return from <= to ? today >= from && today <= to : today >= from || today <= to;
        }

        private static int Day(string name)
        {
            return Array.IndexOf(new string[] { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" }, name);
        }

        private static bool TryIp(string s, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(s)) return false;
            string[] parts = s.Trim().Split('.');
            if (parts.Length != 4) return false;
            byte[] b = new byte[4];
            for (int i = 0; i < 4; i++)
                if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out b[i])) return false;
            bytes = b;
            return true;
        }

        private static uint U(byte[] b)
        {
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        // The URL as a browser hands it to FindProxyForURL: scheme and host lower-cased,
        // the rest untouched.
        internal static string CanonicalUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            string u = url.Trim();
            int scheme = u.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0) return u;
            int authEnd = u.IndexOfAny(new char[] { '/', '?', '#' }, scheme + 3);
            if (authEnd < 0) authEnd = u.Length;
            return u.Substring(0, authEnd).ToLowerInvariant() + u.Substring(authEnd);
        }

        // shExpMatch-style glob: '*' = any run, '?' = any single char. Case-sensitive, like
        // the browsers' implementation (a RegExp without the i flag).
        internal static bool Wildcard(string s, string p)
        {
            int si = 0, pi = 0, star = -1, ss = 0;
            while (si < s.Length)
            {
                if (pi < p.Length && (p[pi] == '?' || (p[pi] == s[si] && p[pi] != '*'))) { si++; pi++; }
                else if (pi < p.Length && p[pi] == '*') { star = pi; ss = si; pi++; }
                else if (star != -1) { pi = star + 1; ss++; si = ss; }
                else return false;
            }
            while (pi < p.Length && p[pi] == '*') pi++;
            return pi == p.Length;
        }
    }
}
