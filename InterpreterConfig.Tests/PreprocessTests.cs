using InterpreterConfig;
using InterpreterConfig.Fanuc.Macro;

namespace InterpreterConfig.Tests;

/// <summary>The preprocessing of blocks: rules that change every block of the NC program before it is read.</summary>
[TestClass]
public sealed class PreprocessTests
{
  private const string Uao = """
    ! (UAO,n) системы координат: 0 — G53, 1 — G54 …
    Replace "(UAO,{N})", "G{N + 53}"
    """;

  private sealed class Messages : ILogicHost
  {
    public List<string> Shown { get; } = [];

    public void Dwell(double seconds) => Shown.Add("пауза");

    public void CallMethod(string name) => Shown.Add("действие");

    public void Warning(string text) => Shown.Add("предупреждение " + text);

    public void Error(string text) => Shown.Add("ошибка " + text);

    public void Origin(double number) => Shown.Add("система координат");
  }

  private static string Preprocess(string logic, string line, Messages? messages = null)
  {
    CommandLogic parsed = CommandLogic.Parse(logic);
    Assert.IsNull(parsed.CheckPreprocess());
    return parsed.Preprocess(line, messages ?? new Messages());
  }

  [TestMethod]
  [DataRow("(UAO,1)", "G54")]
  [DataRow("(UAO,0)", "G53")]
  [DataRow("(UAO,6)", "G59")]
  [DataRow("N10 G0 (UAO,2) X0 Y0", "N10 G0 G55 X0 Y0")]
  [DataRow("(uao,3)", "G56")]                          // the case of the letters does not matter
  [DataRow("(UAO,1) (UAO,2)", "G54 G55")]               // every occurrence
  [DataRow("G0 X10 (КОММЕНТАРИЙ)", "G0 X10 (КОММЕНТАРИЙ)")] // other comments stay
  public void Replace_TurnsUaoIntoTheCoordinateSystem(string line, string expected) =>
    Assert.AreEqual(expected, Preprocess(Uao, line));

  /// <summary>The rules of the interpreter's own file: (UAO,n) and (UTO,n,…).</summary>
  private static string InterpreterRules()
  {
    string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "NewInterpreter", "Logic", "Preprocess.logic"));
    if (!File.Exists(path))
      Assert.Inconclusive($"No {path}");
    return File.ReadAllText(path);
  }

  [TestMethod]
  [DataRow("(UTO,1,X0,Y0,Z36.2)", "G52 X0 Y0 Z36.2")]
  [DataRow("(UTO,1,X100.,Y-50.)", "G52 X100. Y-50.")]
  [DataRow("(UTO,2,Z10.)", "G52 Z10.")]
  [DataRow("(UAO,1) (UTO,1,X10,Y20,Z0)", "G54 G52 X10 Y20 Z0")]
  [DataRow("(UTO,1,X10)", "(UTO,1,X10)")] // a form without a rule stays as it is
  public void InterpreterRules_TurnUtoIntoG52(string line, string expected) =>
    Assert.AreEqual(expected, Preprocess(InterpreterRules(), line));

  [TestMethod]
  public void InterpreterRules_UtoTestProgramHasNoUtoLeft()
  {
    CommandLogic logic = CommandLogic.Parse(InterpreterRules());
    string nc = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Tests", "Fanuc", "uto.nc"));
    var lines = nc.Split('\n').Select(l => logic.Preprocess(l.TrimEnd('\r'), new Messages())).ToList();

    CollectionAssert.Contains(lines, "G52 X100. Y50. Z0");
    CollectionAssert.Contains(lines, "G52 X100. Y0");
    CollectionAssert.Contains(lines, "G52 Z10.");
    CollectionAssert.Contains(lines, "G52 X0 Y0 Z0");
    Assert.IsFalse(lines.Any(l => l.StartsWith("(UTO,", StringComparison.Ordinal)));
  }

  [TestMethod]
  public void Replace_AsWrittenKeepsTheNumberAsItIs() =>
    Assert.AreEqual("G1 X10. Y-2.5", Preprocess("""Replace "GV_X={A}", "X{A}" """ + "\r\n" + """Replace "GV_Y={B}", "Y{B}" """, "G1 GV_X=10. GV_Y=-2.5"));

  [TestMethod]
  public void Replace_WithoutNumbersReplacesTheText() =>
    Assert.AreEqual("M6 T1", Preprocess("""Replace "WZW", "M6" """, "WZW T1"));

  [TestMethod]
  public void Contains_RunsTheRuleOnlyWhereTheTextIs()
  {
    const string logic = """
      if Contains("G91") then
        Replace "G0", "G1"
      """;
    Assert.AreEqual("G91 G1 X1", Preprocess(logic, "G91 G0 X1"));
    Assert.AreEqual("G90 G0 X1", Preprocess(logic, "G90 G0 X1"));
  }

  [TestMethod]
  public void Warning_IsShown()
  {
    var messages = new Messages();
    Preprocess("""if Contains("(URL") then Warning "URL не поддерживается" """, "(URL,1)", messages);
    CollectionAssert.AreEqual(new[] { "предупреждение URL не поддерживается" }, messages.Shown);
  }

  [TestMethod]
  [DataRow("""Replace "(UAO,{N})", "G{P + 53}" """, "{P} нет в образце")]
  [DataRow("""Replace "(UAO,{NN})", "G54" """, "одной латинской буквой")]
  [DataRow("""Replace "{N},{N}", "G54" """, "{N} в образце дважды")]
  [DataRow("""Replace "", "G54" """, "образец Replace пустой")]
  [DataRow("""Replace "(UAO,{N", "G54" """, "Строка 1: { без }")]
  [DataRow("""Replace "A" "B" """, "между образцом и заменой")]
  public void Replace_WrongRulesAreErrorsWithTheirLine(string logic, string expected)
  {
    var error = Assert.ThrowsExactly<FormatException>(() => CommandLogic.Parse(logic));
    StringAssert.Contains(error.Message, expected);
  }

  [TestMethod]
  [DataRow("Delay 2", "Delay в предобработке")]
  [DataRow("Origin 54", "Origin в предобработке")]
  [DataRow("if Defined(X) then Warning \"x\"", "нет аргументов")]
  public void CheckPreprocess_StatementsOfACommandAreNotAllowed(string logic, string expected) =>
    StringAssert.Contains(CommandLogic.Parse(logic).CheckPreprocess(), expected);

  [TestMethod]
  public void Check_ReplaceIsNotAllowedInTheLogicOfACommand() =>
    StringAssert.Contains(CommandLogic.Parse(Uao).Check([], []), "только в предобработке кадров");

  [TestMethod]
  public void Configuration_KeepsTheFileOfThePreprocessing()
  {
    string folder = Path.Combine(Path.GetTempPath(), "preprocess-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
      string path = Path.Combine(folder, "Test.commands.xml");
      new CommandConfiguration { PreprocessFile = CommandConfiguration.DefaultPreprocessFile }.Save(path);
      StringAssert.Contains(File.ReadAllText(path), """<Preprocess File="Logic\Preprocess.logic" />""");

      CommandConfiguration read = CommandConfiguration.Load(path);
      Assert.AreEqual(CommandConfiguration.DefaultPreprocessFile, read.PreprocessFile);
      Assert.AreEqual(Path.Combine(folder, "Logic", "Preprocess.logic"), read.PreprocessPath(path));

      new CommandConfiguration().Save(path);
      Assert.DoesNotContain("Preprocess", File.ReadAllText(path));
      Assert.IsNull(CommandConfiguration.Load(path).PreprocessPath(path));
    }
    finally
    {
      Directory.Delete(folder, true);
    }
  }

  [TestMethod]
  public void Configuration_APreprocessFileOutsideTheFolderIsAnError()
  {
    string path = Path.Combine(Path.GetTempPath(), "preprocess-" + Guid.NewGuid().ToString("N") + ".commands.xml");
    File.WriteAllText(path, """<InterpreterConfiguration FormatVersion="1"><Preprocess File="..\x.logic" /></InterpreterConfiguration>""");
    try
    {
      Assert.ThrowsExactly<FormatException>(() => CommandConfiguration.Load(path));
    }
    finally
    {
      File.Delete(path);
    }
  }

  [TestMethod]
  public void Library_ChangesTheLinesButNotTheProgramNumbers()
  {
    CommandLogic logic = CommandLogic.Parse(Uao);
    MacroLibrary library = MacroLibrary.FromText("%\nO1 (MAIN)\n(UAO,1)\nG0 X0\nM98 P2\nM30\nO2\n(UAO,2)\nM99\n%",
      preprocess: line => logic.Preprocess(line, new Messages()));

    Assert.AreEqual(2, library.PreprocessedLines);
    CollectionAssert.AreEqual(new[] { "G54", "G0 X0", "M98 P2", "M30" }, library.Find("O1")!.Lines.ToArray());
    CollectionAssert.AreEqual(new[] { "G55", "M99" }, library.Find("O2")!.Lines.ToArray());
  }

  [TestMethod]
  public void Runner_GivesTheChangedBlocks()
  {
    CommandLogic logic = CommandLogic.Parse(Uao);
    MacroLibrary nc = MacroLibrary.FromText("%\nO1\n(UAO,1)\nG0 X0 Y0\nM30\n%", preprocess: line => logic.Preprocess(line, new Messages()));
    var runner = new MacroRunner(nc, MacroLibrary.Empty, new Dictionary<string, MacroCall>());
    var blocks = runner.Run(0).Select(b => b.Text).ToList();
    CollectionAssert.Contains(blocks, "G54");
    Assert.IsFalse(blocks.Any(b => b.Contains("UAO")));
  }
}
