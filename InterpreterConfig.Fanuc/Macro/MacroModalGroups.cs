#nullable enable
namespace InterpreterConfig.Fanuc.Macro;

/// <summary>
/// The modal groups of the G codes, as the control keeps them in <c>#4001…#4030</c>. The macro runner's own table: it
/// is how the control behaves, not a reference text, so it does not depend on the reference the editor shows.
/// Non-modal codes (group 00) are not listed.
/// </summary>
internal static class MacroModalGroups
{
  private static readonly Dictionary<string, int> Groups = new Dictionary<string, int>
  {
    ["G0"] = 1, ["G1"] = 1, ["G2"] = 1, ["G3"] = 1, ["G33"] = 1,
    ["G17"] = 2, ["G18"] = 2, ["G19"] = 2,
    ["G90"] = 3, ["G91"] = 3,
    ["G93"] = 5, ["G94"] = 5, ["G95"] = 5,
    ["G20"] = 6, ["G21"] = 6,
    ["G40"] = 7, ["G41"] = 7, ["G42"] = 7,
    ["G43"] = 8, ["G43.1"] = 8, ["G43.4"] = 8, ["G43.5"] = 8, ["G44"] = 8, ["G49"] = 8,
    ["G73"] = 9, ["G74"] = 9, ["G76"] = 9, ["G80"] = 9, ["G81"] = 9, ["G82"] = 9, ["G83"] = 9, ["G84"] = 9,
    ["G85"] = 9, ["G86"] = 9, ["G87"] = 9, ["G88"] = 9, ["G89"] = 9,
    ["G98"] = 10, ["G99"] = 10,
    ["G50"] = 11, ["G51"] = 11,
    ["G66"] = 12, ["G67"] = 12,
    ["G96"] = 13, ["G97"] = 13,
    ["G54"] = 14, ["G54.1"] = 14, ["G55"] = 14, ["G56"] = 14, ["G57"] = 14, ["G58"] = 14, ["G59"] = 14,
    ["G61"] = 15, ["G62"] = 15, ["G63"] = 15, ["G64"] = 15,
    ["G68"] = 16, ["G68.1"] = 16, ["G68.2"] = 16, ["G69"] = 16,
    ["G15"] = 17, ["G16"] = 17,
    ["G12"] = 21, ["G12.1"] = 21, ["G13"] = 21, ["G13.1"] = 21, ["G112"] = 21, ["G113"] = 21,
  }.ToDictionary(g => CommandCode.Normalize(g.Key), g => g.Value, StringComparer.Ordinal);

  /// <summary>Every modal code with its group, for the tests.</summary>
  public static IReadOnlyDictionary<string, int> All => Groups;

  /// <summary>Returns the modal group of a G code, or 0 when the code is not modal or not known.</summary>
  public static int Of(string code) => Groups.GetValueOrDefault(CommandCode.Normalize(code));
}
