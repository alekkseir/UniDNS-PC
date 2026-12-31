using System.Net;
using System.Text;

namespace UniDNS;

// Only the status and a fixed reason code leave the probe. Never persist HTML,
// cookies, redirect targets or details embedded in a provider's error page.
public readonly record struct WebResult(int Code, string? Reason=null)
{
    public const int Limit=128*1024;
    static readonly string[] Regions=[
        "only available in certain regions", "app unavailable", "unsupported country",
        "not available in your region", "not available in your country", "not yet available in your country",
        "isn't available in your region", "isn't available in your country",
        "isn't currently supported in your country", "isn't supported in your country",
        "not supported in your country", "не поддерживается в вашей стране",
        "недоступен в вашей стране", "недоступен в вашем регионе", "недоступно в вашем регионе"
    ];
    static readonly string[] Denials=[
        "unable to load site", "access denied", "just a moment...", "verify you are human",
        "you have been blocked", "доступ запрещен", "доступ запрещён"
    ];

    public static async Task<WebResult> Inspect(HttpResponseMessage response,CancellationToken ct)
    {
        int code=(int)response.StatusCode;
        if (code is >=300 and <400)
        {
            string target=response.Headers.Location?.OriginalString.Split('?','#')[0].ToLowerInvariant() ?? "";
            return new(code,target.Contains("/unavailable") || target.Contains("/unsupported-country")
                || target.Contains("/restricted-region") ? "region" : "redirect");
        }
        if (code==204) return new(code,"empty");
        if (code!=200) return new(code,"http");
        string? type=response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (type is not ("text/html" or "application/xhtml+xml")) return new(code,"unknown");
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        byte[] buffer=new byte[Limit];
        int n=await stream.ReadAtLeastAsync(buffer,Limit,false,ct);
        if (n==0) return new(code,"empty");
        string text=PageText(Encoding.UTF8.GetString(buffer,0,n));
        ct.ThrowIfCancellationRequested();
        if (Regions.Any(text.Contains)) return new(code,"region");
        if (Denials.Any(text.Contains)) return new(code,"blocked");
        return new(code,text.Length==0 ? "unknown" : null);
    }

    // Sample title and page text, skipping scripts (including translation
    // dictionaries), styles and comments. This is a heuristic, not a browser.
    static string PageText(string html)
    {
        var result=new StringBuilder();
        ReadOnlySpan<char> rest=html;
        while (!rest.IsEmpty)
        {
            int open=rest.IndexOf('<');
            if (open<0) { result.Append(rest); break; }
            result.Append(rest[..open]).Append(' ');
            rest=rest[open..];
            if (rest.StartsWith("<!--"))
            {
                int end=rest.IndexOf("-->");
                if (end<0) break;
                rest=rest[(end+3)..];
                continue;
            }
            int close=rest.IndexOf('>');
            if (close<0) break;
            string? skip=rest.StartsWith("<script",StringComparison.OrdinalIgnoreCase) ? "</script" :
                         rest.StartsWith("<style",StringComparison.OrdinalIgnoreCase) ? "</style" : null;
            rest=rest[(close+1)..];
            if (skip==null) continue;
            int stop=rest.IndexOf(skip,StringComparison.OrdinalIgnoreCase);
            if (stop<0) break;
            rest=rest[stop..];
        }
        string decoded=WebUtility.HtmlDecode(result.ToString()).ToLowerInvariant().Replace('’','\'').Replace("…","...");
        return string.Join(' ',decoded.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    }
}
