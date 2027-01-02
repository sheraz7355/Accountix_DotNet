using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Accountix.Web.Ai;

/// <summary>One of the app's own pages as an AI reads it: headings, tables in rows, links, and every form with its fields and choices.</summary>
public static partial class PageText
{
    [GeneratedRegex(@"<!--.*?-->|<(script|style|svg|template|datalist)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Unseen();
    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9]*)((?:[^>""']|""[^""]*""|'[^']*')*)>|([^<]+)|<", RegexOptions.Singleline)]
    private static partial Regex Piece();
    [GeneratedRegex(@"([a-zA-Z_:][-a-zA-Z0-9_:.]*)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+)))?", RegexOptions.Singleline)]
    private static partial Regex Attribute();
    [GeneratedRegex(@"<script\b(?![^>]*\bsrc=)[^>]*>(.*?)</script\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Script();
    [GeneratedRegex(@"<(aside|nav)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Menu();

    [GeneratedRegex(@"<header\b[^>]*class=""topbar[^>]*>.*?</header\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TopBar();

    private static string Main(string html)
    {
        html = TopBar().Replace(html, "");
        int at = html.IndexOf("<main", StringComparison.OrdinalIgnoreCase), end = html.LastIndexOf("</main", StringComparison.OrdinalIgnoreCase);
        return at >= 0 && end > at ? html[at..end] : Menu().Replace(html, "");
    }

    /// <summary>The page's own inline scripts: how a form that is filled by script sends itself.</summary>
    public static string Scripts(string html) => string.Join("\n\n",
        Script().Matches(html).OrderBy(m => m.Index < html.IndexOf("<main", StringComparison.OrdinalIgnoreCase)).Select(m => m.Groups[1].Value.Trim()).Where(s => s.Length > 0));

    /// <param name="path">The page's own address: a link such as ?format=excel belongs to it.</param>
    public static string Read(string html, string path = "")
    {
        string self = path.Split('?')[0];
        var o = new StringBuilder();
        string title = Regex.Match(html, "<title>(.*?)</title>", RegexOptions.Singleline).Groups[1].Value.Trim();
        if (title.Length > 0) o.Append("# ").Append(WebUtility.HtmlDecode(title)).Append('\n');
        string? href = null, choice = null, chosen = null, choiceValue = null, area = null;
        bool picked = false;
        var choices = new List<string>();
        int linkAt = 0, more = 0;
        void Break() { if (o.Length > 0 && o[^1] != '\n') o.Append('\n'); }
        foreach (Match m in Piece().Matches(Unseen().Replace(Main(html), " ")))
        {
            if (m.Groups[4].Success)
            {
                string text = Regex.Replace(WebUtility.HtmlDecode(m.Groups[4].Value), area is null ? @"\s+" : "\r", " ");
                if (choice is not null) { if (choiceValue is not null) AddChoice(text.Trim()); }
                else if (text.Trim().Length > 0 || o.Length > 0 && o[^1] is not (' ' or '\n')) o.Append(o.Length == 0 || o[^1] is ' ' or '\n' ? text.TrimStart() : text);
                continue;
            }
            if (!m.Groups[2].Success) continue;
            bool close = m.Groups[1].Length > 0;
            string tag = m.Groups[2].Value.ToLowerInvariant();
            var at = close ? [] : Attribute().Matches(m.Groups[3].Value).GroupBy(a => a.Groups[1].Value.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Value + g.First().Groups[3].Value + g.First().Groups[4].Value));
            string A(string k) => at.GetValueOrDefault(k, "");
            string Named() => A("name").Length > 0 ? A("name") : A("id").Length > 0 ? "#" + A("id") : "";    // #id: only the page's script reads it
            switch (tag)
            {
                case "h1" or "h2" or "h3" or "h4": Break(); if (!close) o.Append("## "); break;
                case "form":
                    Break();
                    o.Append(close ? "[end of form]\n" : $"[form {(A("method").Length > 0 ? A("method").ToUpperInvariant() : "GET")} {(A("action").Length > 0 ? A("action") : "(this page)")}{(A("id").Length > 0 ? " id=" + A("id") : "")}]\n");
                    break;
                case "input":
                    string type = A("type").Length > 0 ? A("type") : "text", name = Named();
                    if (name is "__RequestVerificationToken" || name.Length == 0) break;
                    o.Append($" [field {name} ({type}{(at.ContainsKey("required") ? ", required" : "")}{(at.ContainsKey("disabled") ? ", locked" : "")}{(at.ContainsKey("checked") ? ", ticked" : "")}) = \"{(type == "password" ? "" : type is "checkbox" or "radio" && !at.ContainsKey("value") ? "on" : A("value"))}\"{(A("form").Length > 0 ? " in form " + A("form") : "")}] ");
                    break;
                case "textarea":
                    if (close) { o.Append("\"] "); area = null; }
                    else { o.Append($" [field {Named()} (long text) = \""); area = A("name"); }
                    break;
                case "select":
                    if (close && choice is not null)
                    {
                        o.Append($" [field {choice} (choose one) = \"{chosen}\"; choices: {string.Join(" | ", choices)}{(more > 0 ? $" | and {more} more" : "")}] ");
                        choice = null;
                    }
                    else if (!close) { choice = Named(); chosen = ""; choices.Clear(); more = 0; choiceValue = null; }
                    break;
                case "option":
                    if (close) { choiceValue = null; break; }
                    (choiceValue, picked) = (at.ContainsKey("value") ? A("value") : "", at.ContainsKey("selected"));
                    if (picked) chosen = choiceValue;
                    break;
                case "button":
                    if (close) o.Append("] ");
                    else o.Append($" [button{(A("name").Length > 0 ? $" {A("name")}={A("value")}" : "")}{(A("formaction").Length > 0 ? " sends to " + A("formaction") : "")}{(A("form").Length > 0 ? " of form " + A("form") : "")}: ");
                    break;
                case "a":
                    if (!close) { href = A("href"); linkAt = o.Length; }
                    else
                    {
                        if (href is { Length: > 1 } && href[0] is '/' or '?' && o.Length > linkAt) o.Append($" ({(href![0] == '?' ? self : "")}{href})");
                        href = null;
                    }
                    break;
                case "td" or "th": if (close) o.Append(" | "); break;
                case "tr" or "br" or "p" or "div" or "li" or "section" or "header" or "table" or "dt" or "label" or "details" or "summary": Break(); break;
            }
        }
        return Regex.Replace(Regex.Replace(o.ToString(), @"[ \t]*\n[ \t]*", "\n"), @"\n{3,}", "\n\n").Trim();

        void AddChoice(string text)
        {
            if (choices.Count < 60) choices.Add(choiceValue == text ? text : $"{choiceValue} = {text}"); else more++;
            choiceValue = null;
        }
    }
}
