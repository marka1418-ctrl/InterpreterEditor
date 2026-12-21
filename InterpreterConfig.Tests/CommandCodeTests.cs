using InterpreterConfig;

namespace InterpreterConfig.Tests;

[TestClass]
public sealed class CommandCodeTests
{
  [TestMethod]
  [DataRow("G1", "G1")]
  [DataRow("g01", "G1")]
  [DataRow("G00", "G0")]
  [DataRow("G43_4", "G43.4")]
  [DataRow("G43.40", "G43.4")]
  [DataRow(" m08 ", "M8")]
  [DataRow("x", "X")]
  [DataRow("G10_9", "G10.9")]
  public void Normalize_GivesProgramSpelling(string input, string expected) =>
    Assert.AreEqual(expected, CommandCode.Normalize(input));

  [TestMethod]
  [DataRow("G", true, 43.4, "G43.4")]
  [DataRow("M", true, 8.0, "M8")]
  [DataRow("x", false, 12.5, "X")]
  public void OfRegister_GivesTheCodeTheRegisterRead(string address, bool hasValues, double value, string expected) =>
    Assert.AreEqual(expected, CommandCode.OfRegister(address, hasValues, value));

  [TestMethod]
  public void Make_UsesInvariantPoint() =>
    Assert.AreEqual("G53.1", CommandCode.Make("g", 53.1));

  [TestMethod]
  public void Compare_OrdersByAddressThenValue()
  {
    string[] codes = ["G10", "M3", "G2", "G1", "X", "G1.5"];
    string[] sorted = [.. codes.Order(Comparer<string>.Create(CommandCode.Compare))];
    CollectionAssert.AreEqual(new[] { "G1", "G1.5", "G2", "G10", "M3", "X" }, sorted);
  }

  [TestMethod]
  public void Split_BareAddressHasNoValue() =>
    Assert.AreEqual(("F", (double?)null), CommandCode.Split("f"));

  [TestMethod]
  public void IsWord_TwoOrMoreLettersThatAreNotTheMacroLanguage()
  {
    Assert.IsTrue(CommandCode.IsWord("WZW"));
    Assert.IsTrue(CommandCode.IsWord("wzw"));
    Assert.IsFalse(CommandCode.IsWord("X"));
    Assert.IsFalse(CommandCode.IsWord("M6"));
    Assert.IsFalse(CommandCode.IsWord("GOTO"));
    Assert.IsFalse(CommandCode.IsWord("ПУСК"));
    Assert.AreEqual("WZW", CommandCode.Normalize("wzw"));
  }
}
