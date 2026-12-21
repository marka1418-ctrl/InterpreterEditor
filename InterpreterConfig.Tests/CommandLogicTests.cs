using InterpreterConfig;

namespace InterpreterConfig.Tests;

[TestClass]
public sealed class CommandLogicTests
{
  private const string Dwell = """
    ! G4: секунды X и U, миллисекунды P
    program G4
      if Defined(X) then
        Delay X
      else if Defined(U) then
        Delay U
      else if Defined(P) then begin
        Delay P
      end else
        Warning "G4 без времени"
    end
    """;

  /// <summary>The arguments of G4: the unit of a dwell.</summary>
  private static readonly CommandArgument[] DwellArguments =
  [
    new() { Address = "X", Unit = ArgumentUnit.Seconds },
    new() { Address = "U", Unit = ArgumentUnit.Seconds },
    new() { Address = "P", Unit = ArgumentUnit.Milliseconds },
    new() { Address = "Q", Unit = ArgumentUnit.Number },
    new() { Address = "R", Unit = ArgumentUnit.Number },
  ];

  private static readonly string[] Methods = ["CoolantOn", "CoolantOff", "SpindleStop"];

  /// <summary>Records what the logic does.</summary>
  private sealed class Recorder : ILogicHost
  {
    public List<string> Done { get; } = [];

    public void Dwell(double seconds) => Done.Add($"пауза {seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

    public void CallMethod(string name) => Done.Add($"действие {name}");

    public void Warning(string text) => Done.Add($"предупреждение {text}");

    public void Error(string text) => Done.Add($"ошибка {text}");

    public void Origin(double number) => Done.Add($"система координат {number.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
  }

  private static List<string> Run(string logic, params (string Address, string Value)[] block)
  {
    var recorder = new Recorder();
    CommandLogic.Parse(logic).Run(block.ToDictionary(b => b.Address, b => b.Value), DwellArguments, recorder);
    return recorder.Done;
  }

  [TestMethod]
  [DataRow("X", "1.5", "пауза 1.5")]
  [DataRow("X", "1000", "пауза 1")]     // seconds without a point: thousandths
  [DataRow("U", "2.", "пауза 2")]
  [DataRow("P", "1500", "пауза 1.5")]   // the unit of P is milliseconds
  public void Dwell_TakesTheFirstWrittenTimeInTheUnitOfItsArgument(string address, string value, string expected) =>
    CollectionAssert.AreEqual(new[] { expected }, Run(Dwell, (address, value)));

  [TestMethod]
  public void Dwell_TheFirstBranchWins() =>
    CollectionAssert.AreEqual(new[] { "пауза 2" }, Run(Dwell, ("P", "500"), ("X", "2.")));

  [TestMethod]
  public void Dwell_ElseWhenNothingIsWritten() =>
    CollectionAssert.AreEqual(new[] { "предупреждение G4 без времени" }, Run(Dwell));

  [TestMethod]
  public void Dwell_APointInMillisecondsIsWarned() =>
    CollectionAssert.AreEqual(new[] { "предупреждение P1.5: время в миллисекундах пишется без точки.", "пауза 0.0015" },
      Run(Dwell, ("P", "1.5")));

  [TestMethod]
  public void Statements_CompareCombineAndSeparate()
  {
    // without program … end; ; between statements, begin … end
    const string logic = """
      if (Q > 0) and Defined(R) then begin Call CoolantOn; Delay 0.5 end
      else if (Q = 0) or not Defined(R) then
        Call CoolantOff
      DELAY 0.2   ! words in any case
      """;

    CollectionAssert.AreEqual(new[] { "действие CoolantOn", "пауза 0.5", "пауза 0.2" }, Run(logic, ("Q", "3"), ("R", "1")));
    CollectionAssert.AreEqual(new[] { "действие CoolantOff", "пауза 0.2" }, Run(logic, ("Q", "3")));
    CollectionAssert.AreEqual(new[] { "пауза 0.2" }, Run(logic, ("Q", "-1"), ("R", "1")));
  }

  /// <summary>G54.1 P1…P48: the additional coordinate systems of Fanuc as coordinate systems of the project.</summary>
  private const string AdditionalCoordinateSystem = """
    program G54.1
      if not Defined(P) then
        Error "G54.1 без P — номер дополнительной системы координат"
      else if (P < 1) or (P > 48) then
        Error "G54.1: P должен быть 1…48"
      else
        Origin P + 100          ! номер системы координат в проекте
    end
    """;

  [TestMethod]
  public void Origin_TakesTheNumberComputedFromTheArguments()
  {
    CollectionAssert.AreEqual(new[] { "система координат 101" }, Run(AdditionalCoordinateSystem, ("P", "1")));
    CollectionAssert.AreEqual(new[] { "система координат 148" }, Run(AdditionalCoordinateSystem, ("P", "48")));
    CollectionAssert.AreEqual(new[] { "ошибка G54.1: P должен быть 1…48" }, Run(AdditionalCoordinateSystem, ("P", "49")));
    CollectionAssert.AreEqual(new[] { "ошибка G54.1 без P — номер дополнительной системы координат" }, Run(AdditionalCoordinateSystem));
    Assert.IsNull(CommandLogic.Parse(AdditionalCoordinateSystem).Check(DwellArguments, Methods));
  }

  [TestMethod]
  [DataRow("Origin 54", "54")]
  [DataRow("Origin P+100", "105")]
  [DataRow("Origin 100 + P * 2", "110")]      // * before +
  [DataRow("Origin (P - 1) * 10 + 200", "240")]
  [DataRow("Origin P-1", "4")]                // a minus after an argument subtracts
  [DataRow("Origin -P + 60", "55")]
  [DataRow("Origin P / 5 + 53", "54")]
  public void Origin_Arithmetic(string logic, string expected) =>
    CollectionAssert.AreEqual(new[] { "система координат " + expected }, Run(logic, ("P", "5")));

  [TestMethod]
  public void Origin_WithoutTheArgumentOrNotPositive_DoesNotSwitch()
  {
    CollectionAssert.AreEqual(new[] { "предупреждение Origin: в кадре нет P, система координат не переключена." }, Run("Origin P + 100"));
    StringAssert.Contains(Run("Origin P - 10", ("P", "5")).Single(), "должен быть больше 0");
  }

  [TestMethod]
  public void Compare_NegativeNumbersStillRead() =>
    CollectionAssert.AreEqual(new[] { "пауза 1" }, Run("if Q > -5 then Delay 1", ("Q", "-1")));

  [TestMethod]
  public void Check_TellsWhatTheCommandLacks()
  {
    Assert.IsNull(CommandLogic.Parse(Dwell).Check(DwellArguments, Methods));
    StringAssert.Contains(CommandLogic.Parse("\nif Defined(Z) then Call CoolantOn").Check(DwellArguments, Methods), "Строка 2: у команды нет аргумента Z");
    StringAssert.Contains(CommandLogic.Parse("Delay Q").Check(DwellArguments, Methods), "единица «число»");
    StringAssert.Contains(CommandLogic.Parse("Call Explode").Check(DwellArguments, Methods), "неизвестное действие Explode");
  }

  [TestMethod]
  public void Check_ABranchCopiedWithItsConditionNeverRuns()
  {
    // the user added K and copied the branch of P without changing its condition
    const string logic = """
      program G4
        if Defined(X) then
          Delay X
        else if Defined(P) then
          Delay P
        else if Defined(P) then
          Delay K
        else
          Warning "нет времени"
      end
      """;
    var arguments = DwellArguments.Append(new CommandArgument { Address = "K", Unit = ArgumentUnit.Milliseconds }).ToList();

    Assert.AreEqual("Строка 6: это условие уже проверено в строке 4 — ветвь никогда не выполнится.",
      CommandLogic.Parse(logic).Check(arguments, Methods));
    Assert.IsNull(CommandLogic.Parse(logic.Replace("if Defined(P) then\n    Delay K", "if Defined(K) then\n    Delay K")
      .Replace("if Defined(P) then\r\n    Delay K", "if Defined(K) then\r\n    Delay K")).Check(arguments, Methods));
  }

  [TestMethod]
  public void Parse_TheHelpOfANewFileIsOnlyComments() =>
    CollectionAssert.AreEqual(Array.Empty<string>(), Run(CommandLogic.Help + "program G4\r\nend\r\n"));

  [TestMethod]
  [DataRow("else Delay 1", "Строка 1", "«else» не на своём месте")]
  [DataRow("program G4\nDelay 1", "Строка 2", "ожидалось end в конце программы")]
  [DataRow("program G4\nend\nDelay 1", "Строка 3", "после конца программы")]
  [DataRow("if Defined(X)\nDelay X", "Строка 2", "ожидалось then")]
  [DataRow("begin\nDelay 1", "Строка 2", "begin без end")]
  [DataRow("if Defined(N) then Delay 1", "Строка 1", "не адрес")]
  [DataRow("Jump 5", "Строка 1", "неизвестная команда")]
  [DataRow("Warning \"без конца", "Строка 1", "кавычкой")]
  [DataRow("if X ~ 1 then Delay 1", "Строка 1", "непонятный знак")]
  [DataRow("\n\nif X > один then Delay 1", "Строка 3", "не число")]
  public void Parse_RejectsWithTheLine(string logic, string line, string reason)
  {
    var error = Assert.ThrowsExactly<FormatException>(() => CommandLogic.Parse(logic));

    StringAssert.StartsWith(error.Message, line);
    StringAssert.Contains(error.Message, reason);
  }
}
