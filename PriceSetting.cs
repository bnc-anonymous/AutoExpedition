using System;
using System.Collections.Generic;
using System.Reflection;
using ExileCore2.Shared.Nodes;
using Hexa.NET.ImGui;
using Newtonsoft.Json;

namespace AutoExpedition;

/// <summary>
/// A price setting: an amount, and the currency it is in.
///
/// Every price threshold the player sets is one of these, and FollowPriceIn converts each to the Price in currency
/// (Display > Prices) once both rates are known. The currency is stored with each amount rather than once for all of
/// them, so the two cannot disagree. A reset puts a setting back to its default in chaos, and an old settings file
/// carries each value over in the currency it was saved in; in both cases the amount means what it says until
/// FollowPriceIn converts it.
///
/// A conversion is made at the rates of the moment, so changing Price in changes nothing the plugin decides at that
/// moment. From then on a threshold moves with its currency's price.
///
/// Amount's range is in chaos, the default currency; Draw scales it to the setting's own currency. Drawn by Draw from a
/// CustomNode beside it, because a [Menu] label is fixed and this one names the currency.
/// </summary>
public class PriceSetting
{
    public const string Exalted = "Exalted";
    public const string Chaos = "Chaos";
    public const string Divine = "Divine";

    /// <summary>What Price in offers, smallest currency first.</summary>
    public static readonly List<string> Currencies = [Exalted, Chaos, Divine];

    public RangeNode<float> Amount { get; set; } = new RangeNode<float>(0f, 0f, 100f);

    public TextNode Currency { get; set; } = new TextNode(Chaos);

    public PriceSetting()
    {
    }

    /// <summary>A setting whose default and slider maximum are in chaos.</summary>
    public PriceSetting(float chaos, float maxChaos)
    {
        Amount = new RangeNode<float>(chaos, 0f, maxChaos);
    }

    /// <summary>The amount in exalts at the rates in use; 0 while its currency's rate has not been read.</summary>
    [JsonIgnore]
    public double Exalts => Amount.Value * Valuation.ExaltsPerCurrency(Currency.Value);

    /// <summary>Whether its currency's rate has been read, so Exalts is the setting rather than a stand-in 0.</summary>
    [JsonIgnore]
    public bool Priced => Valuation.ExaltsPerCurrency(Currency.Value) > 0d;

    /// <summary>"2.5 divines", for the dump and the log.</summary>
    [JsonIgnore]
    public string Said => $"{Amount.Value:0.###} {Word(Currency.Value)}";

    /// <summary>The currency as a label says it: "chaos", "divines", "exalts".</summary>
    public static string Word(string currency) => currency switch
    {
        Divine => "divines",
        Chaos => "chaos",
        Exalted => "exalts",
        _ => currency,
    };

    /// <summary>
    /// A converted amount, to four significant figures. Fixed decimal places lost a small amount on the way to a large
    /// currency: 1 chaos was 0.04 divines and came back as 1.03 chaos. Four figures keep a round trip within about one
    /// part in two thousand.
    /// </summary>
    private static double Rounded(double amount)
    {
        if (amount <= 0d || double.IsNaN(amount) || double.IsInfinity(amount))
            return Math.Max(0d, double.IsNaN(amount) ? 0d : amount);

        var scale = Math.Pow(10d, 3 - Math.Floor(Math.Log10(amount)));

        return Math.Round(amount * scale) / scale;
    }

    /// <summary>
    /// Converts every price setting not in the Price in currency, where both its rate and that currency's are known.
    /// Called every tick, so a setting left waiting for a rate converts as soon as NinjaPricer, or the stored rates,
    /// supply it. Returns how many are left waiting.
    ///
    /// The amount and the currency are two writes, and the solver threads read Exalts without a lock, so a read between
    /// them sees the new amount in the old currency. That happens once per setting per change of Price in, and the
    /// next read is right.
    /// </summary>
    internal static int FollowPriceIn(AutoExpeditionSettings settings)
    {
        var to = settings?.Display?.Prices?.PriceIn?.Value;
        var toRate = Valuation.ExaltsPerCurrency(to);
        var waiting = 0;

        if (settings == null)
            return 0;

        foreach (var (_, price) in AllIn(settings))
        {
            if (price.Currency.Value == to)
                continue;

            var fromRate = Valuation.ExaltsPerCurrency(price.Currency.Value);

            if (fromRate <= 0d || toRate <= 0d)
            {
                waiting++;
                continue;
            }

            price.Amount.Value = (float)Rounded(price.Amount.Value * fromRate / toRate);
            price.Currency.Value = to;
        }

        return waiting;
    }

    private static AutoExpeditionSettings _walked;
    private static List<(string Path, PriceSetting Price)> _all = [];

    /// <summary>
    /// Every price setting in the settings, with its path, found by walking the settings as ResetAll does: there is no
    /// list of them to keep up to date. Walked again when the settings object is replaced.
    /// </summary>
    internal static IReadOnlyList<(string Path, PriceSetting Price)> AllIn(AutoExpeditionSettings settings)
    {
        if (!ReferenceEquals(settings, _walked))
        {
            var found = new List<(string, PriceSetting)>();
            Walk(settings, "", found, new HashSet<object>(ReferenceEqualityComparer.Instance));
            _all = found;
            _walked = settings;
        }

        return _all;
    }

    private static void Walk(object section, string path, List<(string, PriceSetting)> found, HashSet<object> seen)
    {
        if (section == null || !seen.Add(section))
            return;

        foreach (var property in section.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.PropertyType.IsValueType ||
                property.PropertyType == typeof(string))
                continue;

            var value = Safe.Read(() => property.GetValue(section), null);

            if (value is PriceSetting price)
                found.Add((path + "." + property.Name, price));
            else if (value != null && value.GetType().Namespace == typeof(PriceSetting).Namespace)
                Walk(value, path + "." + property.Name, found, seen);
        }
    }

    /// <summary>
    /// Draws a price setting as a slider labelled with its currency - "Count rewards only above (chaos)" - for the
    /// CustomNode beside it. The id leaves the currency out, so a conversion does not reset the slider's state.
    /// </summary>
    internal static void Draw(string label, string help, Func<AutoExpeditionSettings, PriceSetting> priceOf)
    {
        if (Dump.Settings is not { } settings || Safe.Read(() => priceOf(settings), null) is not { } price)
            return;

        var currency = price.Currency.Value;
        var value = price.Amount.Value;
        var max = Math.Max(value, MaxIn(price, currency));

        // Four significant figures, as Rounded keeps them: "0.03904", "64.04", "600".
        if (ImGui.SliderFloat($"{label} ({Word(currency)})###aePrice{label}", ref value, 0f, max, "%.4g"))
            price.Amount.Value = Math.Max(0f, value);

        if (help.Length > 0 && ImGui.IsItemHovered())
            ImGui.SetTooltip(help);
    }

    /// <summary>
    /// The slider's top in the setting's currency: Amount's maximum, which is in chaos, at the rates in use, rounded
    /// up to 1, 2 or 5 of a power of ten. Amount's maximum as it stands while a rate is unknown.
    /// </summary>
    private static float MaxIn(PriceSetting price, string currency)
    {
        var chaos = Valuation.ExaltsPerCurrency(Chaos);
        var own = Valuation.ExaltsPerCurrency(currency);

        if (currency == Chaos || chaos <= 0d || own <= 0d)
            return price.Amount.Max;

        var max = price.Amount.Max * chaos / own;
        var power = Math.Pow(10d, Math.Floor(Math.Log10(max)));

        foreach (var step in new[] { 1d, 2d, 5d, 10d })
            if (step * power >= max - 1e-9)
                return (float)(step * power);

        return (float)max;
    }
}
