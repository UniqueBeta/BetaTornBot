using BetaTornBot.Modules.WarModule.WarCalcs.WarPay;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using WarPay;

public static class WarPayHtml
{
    private const int MaxLen = 1800;
    private static readonly CultureInfo inv = CultureInfo.InvariantCulture;

    // Colours (same as the template)
    private const string Bg = "#171b20";
    private const string Panel = "#242a30";
    private const string RowAlt = "#2b3138";
    private const string HeaderRow = "#343b42";
    private const string Border = "#454b52";
    private const string RowBorder = "#383e44";
    private const string Gold = "#e7c77c";
    private const string GoldDark = "#c49a45";

    private const string OuterOpen =
        "<div style='max-width:750px;margin:15px auto;padding:12px;box-sizing:border-box;background:" + Bg +
        ";border:1px solid " + Border + ";border-radius:8px;color:#ddd;font-family:Arial,sans-serif'>";

    // Each member takes two lines so it fits a phone: name, score and pay on the first, the hit counts on the second.
    private static readonly string[] StatNames = { "WAR", "BONUS", "OUT", "ASST", "HOSP", "SAVE" };

    // Member panel opening + title + column headers (all divs, no tables)
    private static readonly string MemberStart =
        "<div style='background:" + Panel + ";border:1px solid " + Border + ";border-radius:5px;padding:8px'>" +
        "<div style='text-align:center;font-size:13px;font-weight:bold;letter-spacing:2px;color:" + Gold + ";padding:10px 0 15px 0'>MEMBER PAYOUTS</div>" +
        "<div style='background:" + HeaderRow + ";padding:10px 8px;border-bottom:2px solid " + GoldDark + ";font-size:0'>" +
        Cell("NAME", 36, "12px", "font-weight:bold;color:" + Gold) +
        Cell("SCORE", 22, "12px", "font-weight:bold;color:" + Gold + ";text-align:right") +
        Cell("PAY", 42, "12px", "font-weight:bold;color:" + Gold + ";text-align:right") +
        "</div>";

    private const string MemberEnd = "</div>";   // member panel
    private const string OuterEnd = "</div>";    // outer wrapper

    /// <summary>
    /// Builds ONE html document and cuts it into pieces of at most 1800 chars.
    /// Cuts only fall between elements, never inside a tag.
    /// string.Concat(result) gives back the complete document.
    /// The member table has the same columns and total row as the Discord table, and
    /// <paramref name="settings"/> (the arguments the war pay was run with) is listed under it.
    /// </summary>
    public static List<string> Build(
        WarPayResult result,
        decimal totalCacheValue,
        decimal factionTake,   // whole-number percent: 20 = 20%
        bool fullstats,
        string subtitle = "",
        IReadOnlyList<KeyValuePair<string, string>>? settings = null)
    {
        decimal payoutPool = totalCacheValue - (totalCacheValue * factionTake / 100m);

        var pieces = new List<string> { OuterOpen, HeaderBlock(subtitle) };

        if (fullstats)
            pieces.Add(SummaryBlock(totalCacheValue, factionTake, payoutPool));

        pieces.Add(MemberStart);

        var players = result.Players.ToList();
        for (int i = 0; i < players.Count; i++)
        {
            var p = players[i];
            string bg = i % 2 == 0 ? Panel : RowAlt;
            string border = i == players.Count - 1 ? "" : "border-bottom:1px solid " + RowBorder + ";";

            pieces.Add(
                "<div style='background:" + bg + ";padding:10px 8px;" + border + "font-size:0'>" +
                Cell(Enc(p.Name), 36, "13px", "word-break:break-word") +
                Cell(p.Score.ToString("N0", inv), 22, "13px", "text-align:right") +
                Cell("$" + p.Payout.ToString("N0", inv), 42, "13px", "text-align:right;color:" + Gold) +
                Stats(p.WarHits, p.BonusHits, p.OutsideHits, p.AssistHits, p.HospitalHits, p.ChainSavingHits) +
                "</div>");
        }

        // Total row, the same as the last row of the Discord table.
        pieces.Add(
            "<div style='background:" + HeaderRow + ";padding:10px 8px;border-top:2px solid " + GoldDark + ";font-size:0;font-weight:bold'>" +
            Cell("TOTAL", 36, "13px", "color:" + Gold) +
            Cell(result.TotalScore.ToString("N0", inv), 22, "13px", "text-align:right") +
            Cell("$" + players.Sum(x => x.Payout).ToString("N0", inv), 42, "13px", "text-align:right;color:" + Gold) +
            Stats(players.Sum(x => x.WarHits), players.Sum(x => x.BonusHits), players.Sum(x => x.OutsideHits),
                  players.Sum(x => x.AssistHits), players.Sum(x => x.HospitalHits), players.Sum(x => x.ChainSavingHits)) +
            "</div>");

        pieces.Add(MemberEnd);

        if (settings is { Count: > 0 })
            pieces.Add(SettingsBlock(settings));

        pieces.Add(OuterEnd);

        // Pack greedily into chunks <= MaxLen
        var chunks = new List<string>();
        var cur = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (cur.Length > 0 && cur.Length + piece.Length > MaxLen)
            {
                chunks.Add(cur.ToString());
                cur.Clear();
            }
            cur.Append(piece);
        }
        if (cur.Length > 0) chunks.Add(cur.ToString());

        return chunks;
    }

    private static string HeaderBlock(string subtitle)
    {
        var sb = new StringBuilder();
        sb.Append("<div style='text-align:center;padding:15px 10px;border-bottom:2px solid " + GoldDark + ";margin-bottom:20px'>");
        sb.Append("<div style='font-size:28px;font-weight:bold;letter-spacing:4px;color:#fff'>WAR PAY RESULTS</div>");
        if (!string.IsNullOrWhiteSpace(subtitle))
            sb.Append("<div style='font-size:12px;color:#999;margin-top:6px;letter-spacing:2px'>" + Enc(subtitle.ToUpperInvariant()) + "</div>");
        sb.Append("</div>");
        return sb.ToString();
    }

    // The arguments the war pay was run with, so the page explains its own numbers.
    private static string SettingsBlock(IReadOnlyList<KeyValuePair<string, string>> settings)
    {
        var sb = new StringBuilder();
        sb.Append("<div style='background:" + Panel + ";border:1px solid " + Border + ";border-radius:5px;padding:12px;margin-top:20px'>");
        sb.Append("<div style='text-align:center;font-size:13px;font-weight:bold;letter-spacing:2px;color:" + Gold + ";padding:0 0 15px 0'>SETTINGS USED</div>");
        for (int i = 0; i < settings.Count; i++)
        {
            string border = i == settings.Count - 1 ? "" : "border-bottom:1px solid " + Border + ";";
            sb.Append("<div style='padding:8px 5px;" + border + "font-size:0'>" +
                      Cell(Enc(settings[i].Key), 65, "13px", "") +
                      Cell(Enc(settings[i].Value), 35, "13px", "text-align:right;color:" + Gold + ";font-weight:bold") +
                      "</div>");
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    // The six hit counts as a second line: a small label over each number.
    private static string Stats(params int[] values)
    {
        var sb = new StringBuilder("<div style='font-size:0;margin-top:6px'>");
        for (int i = 0; i < StatNames.Length; i++)
        {
            sb.Append("<div style='display:inline-block;width:16.66%;text-align:center;vertical-align:top'>" +
                      "<div style='font-size:10px;color:#999;letter-spacing:1px'>" + StatNames[i] + "</div>" +
                      "<div style='font-size:13px;color:#ddd'>" + values[i].ToString(inv) + "</div></div>");
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    private static string SummaryBlock(decimal cache, decimal take, decimal pool)
    {
        var sb = new StringBuilder();
        sb.Append("<div style='background:" + Panel + ";border:1px solid " + Border + ";border-radius:5px;padding:12px;margin-bottom:20px'>");
        sb.Append("<div style='text-align:center;font-size:13px;font-weight:bold;letter-spacing:2px;color:" + Gold + ";padding:0 0 15px 0'>WAR PAYOUT SUMMARY</div>");
        sb.Append(SummaryRow("Total Cache Value", "$" + cache.ToString("N0", inv), false));
        sb.Append(SummaryRow("Faction Take", take.ToString("0.##", inv) + "%", false));
        sb.Append(SummaryRow("Total Member Payout", "$" + pool.ToString("N0", inv), true));
        sb.Append("</div>");
        return sb.ToString();
    }

    private static string SummaryRow(string label, string value, bool big)
    {
        string border = big ? "" : "border-bottom:1px solid " + Border + ";";
        string pad = big ? "12px 5px" : "10px 5px";
        string labelStyle = big ? "font-weight:bold;color:#fff" : "";
        string valueSize = big ? "18px" : "14px";
        return "<div style='padding:" + pad + ";" + border + "font-size:0'>" +
               Cell(label, big ? 48 : 55, "14px", labelStyle) +
               Cell(value, big ? 52 : 45, valueSize, "text-align:right;color:" + Gold + ";font-weight:bold") +
               "</div>";
    }

    private static string Cell(string content, int widthPct, string fontSize, string extraStyle) =>
        "<div style='display:inline-block;width:" + widthPct + "%;font-size:" + fontSize + ";vertical-align:middle" +
        (extraStyle.Length > 0 ? ";" + extraStyle : "") + "'>" + content + "</div>";

    private static string Enc(string s) => WebUtility.HtmlEncode(s ?? "");
}
