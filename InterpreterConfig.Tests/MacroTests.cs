using InterpreterConfig.Fanuc.Macro;

namespace InterpreterConfig.Tests;

[TestClass]
public sealed class MacroTests
{
  private static List<string> Run(string nc, MacroLibrary? external = null, Dictionary<string, string>? calls = null) =>
    RunWith(nc, external ?? MacroLibrary.Empty, calls?.ToDictionary(c => c.Key, c => new MacroCall(c.Value)) ?? []);

  private static List<string> RunWith(string nc, MacroLibrary external, Dictionary<string, MacroCall> calls) =>
    new MacroRunner(MacroLibrary.FromText(nc), external, calls).Run().Select(b => b.Text).ToList();

  private static MacroLibrary CyclePrograms()
  {
    string folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "NewInterpreter", "Programs"));
    if (!Directory.Exists(Path.Combine(folder, "subprog")))
      Assert.Inconclusive($"No cycle programs in {folder}");
    return MacroLibrary.Load(folder);
  }

  /// <summary>G81 as configured for the machine: Z R required, Z R F remembered to G80.</summary>
  private static Dictionary<string, MacroCall> DrillCycle() => new()
  {
    ["G81"] = new MacroCall("O9081", cycle: true,
    [
      new('X', 24), new('Y', 25),
      new('Z', 26, Required: true, Modal: true), new('R', 18, Required: true, Modal: true), new('F', 9, Modal: true),
    ]),
  };

  private static MacroLibrary Folder(params (string File, string Text)[] files)
  {
    string folder = Directory.CreateTempSubdirectory("programs-").FullName;
    foreach (var (file, text) in files)
    {
      string path = Path.Combine(folder, file);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, text);
    }
    return MacroLibrary.Load(folder);
  }

  [TestMethod]
  public void Words_GetTheValuesOfTheVariables()
  {
    var blocks = Run("""
      #1=10
      #2=#1/4+1
      G1 X#1 Y-#2 Z[#1*2] F100
      G[#1*9] X1.5
      """);

    CollectionAssert.AreEqual(new[] { "G1 X10. Y-3.5 Z20. F100", "G90 X1.5" }, blocks);
  }

  [TestMethod]
  public void Expressions_FollowThePrioritiesOfTheControl()
  {
    var blocks = Run("""
      #1=2+3*4
      #2=[2+3]*4
      #3=SQRT[16]+ABS[-2]+FIX[-1.5]+FUP[1.2]
      #4=ATAN[1]/[-1]
      #5=7 MOD 4
      #6=3 AND 5
      #7=ROUND[2.5]
      X#1 Y#2 Z#3 A#4 B#5 C#6 U#7
      """);

    // 4 + 2 + FIX[-1.5]=-1 + FUP[1.2]=2
    CollectionAssert.AreEqual(new[] { "X14. Y20. Z7. A135. B3. C1. U3." }, blocks);
  }

  [TestMethod]
  public void VacantVariable_DiffersFromZeroOnlyInEqualAndNotEqual()
  {
    var blocks = Run("""
      IF[#0NE#19]GOTO15
      X1.
      N15
      IF[#1EQ0]GOTO16
      Y1.
      N16
      #2=#1+5
      Z#2 A#1
      """);

    // #19 is vacant: NE false, X1. runs; vacant EQ 0 false: Y1. runs; A#1 is not given
    CollectionAssert.AreEqual(new[] { "X1.", "Y1.", "Z5." }, blocks);
  }

  [TestMethod]
  public void Jumps_AndLoops()
  {
    var blocks = Run("""
      #1=0
      N10 #1=#1+1
      IF [#1 LT 3] GOTO 10
      #2=0
      WHILE [#2 LT 2] DO1
      G0 X#2
      #2=#2+1
      END1
      G1 Z#1
      M30
      G0 X99.
      """);

    CollectionAssert.AreEqual(new[] { "G0 X0.", "G0 X1.", "G1 Z3.", "M30" }, blocks);
  }

  [TestMethod]
  public void G65_GivesTheArgumentsAsLocalVariables()
  {
    var blocks = Run("""
      #1=99
      G65 P9010 A1. X10 Y10. I1. J2. I3.
      G0 X#1
      M30
      O9010
      G1 X#24 Y#25 Z#1 A#4 B#5 C#7
      #1=5
      M99
      """);

    // X10 without a point is 0.01 mm; the second I goes to #7; #1 of the caller stays
    CollectionAssert.AreEqual(new[] { "G1 X0.01 Y10. Z1. A1. B2. C3.", "G0 X99.", "M30" }, blocks);
  }

  [TestMethod]
  public void G66_CallsTheProgramAfterEveryMoveToG67()
  {
    var blocks = Run("""
      G0 X0. Y0.
      G66 P9100 Z-5. R2.
      X10.
      M8
      X20. Y5.
      G67
      X30.
      M30
      O9100
      G1 Z#26 F#18
      G0 Z2.
      M99
      """);

    // the block of G66 does not move; M8 has no move: no call; the moves of O9100 do not call it again
    CollectionAssert.AreEqual(new[]
    {
      "G0 X0. Y0.",
      "X10.", "G1 Z-5. F2.", "G0 Z2.",
      "M8",
      "X20. Y5.", "G1 Z-5. F2.", "G0 Z2.",
      "X30.", "M30",
    }, blocks);
  }

  [TestMethod]
  public void G66_AProgramThatIsNotThereIsAnAlarmAtG66()
  {
    var e = Assert.Throws<MacroException>(() => Run("G66 P9999\nX1.\nM30\n"));
    StringAssert.Contains(e.Message, "O9999");
  }

  [TestMethod]
  public void M98_SharesTheLocalVariablesAndRepeats()
  {
    var blocks = Run("""
      #1=0
      G0 X1. M98 P100 L2
      Z#1
      M30
      O100
      #1=#1+1
      M99
      """);

    CollectionAssert.AreEqual(new[] { "G0 X1.", "Z2.", "M30" }, blocks);
  }

  [TestMethod]
  public void M98_ReadsTheRepeatsFromP()
  {
    var blocks = Run("""
      M98 P30010
      M30
      O0010
      G91 X1.
      M99
      """);

    CollectionAssert.AreEqual(new[] { "G91 X1.", "G91 X1.", "G91 X1.", "M30" }, blocks);
  }

  [TestMethod]
  public void ProgramOfTheMachine_IsFoundBeforeTheOneOfTheProgram()
  {
    var folder = Folder(("subprog\\anything.txt", "%\nO9010(MACHINE)\nG0 X1.\nM99\n%\n"));
    var blocks = Run("""
      G65 P9010
      M30
      O9010
      G0 X2.
      M99
      """, folder);

    CollectionAssert.AreEqual(new[] { "G0 X1.", "M30" }, blocks);
    Assert.AreEqual("MACHINE", folder.Find("O9010")!.Title);
  }

  [TestMethod]
  public void Folder_ReadsFilesAsTheControlPunchesThem()
  {
    var folder = Folder(
      ("ALL-PROG.TXT", "%\r\nO0081 (DRILL)\r\nG1 Z#26\r\nM99\r\nO0082\r\nM99\r\n%\r\n"),
      ("ToolChange.prg", "G0 G90 G49 M5\nM99\n"),
      ("O0081", "O81\nM99\n"));

    CollectionAssert.AreEquivalent(new[] { "O81", "O82", "TOOLCHANGE" }, folder.Programs.Keys.ToArray());
    Assert.HasCount(1, folder.Problems, string.Join("; ", folder.Problems)); // O81 twice
    StringAssert.Contains(folder.Problems[0], "O81");
    Assert.AreEqual(3, folder.Find("o81")!.FirstLine); // after % and the line with the number
  }

  [TestMethod]
  public void SystemVariables_GiveTheModalState()
  {
    var blocks = Run("""
      #1=#4003
      #2=#4109
      G91 G18 F200
      #3=#4003
      #4=#4002
      #5=#4109
      X#1 Y#3 Z#4 A#5 B#2
      G90 X10. Y5.
      G91 X2.5
      #6=#5001
      U#6
      """);

    CollectionAssert.AreEqual(new[] { "G91 G18 F200", "X90. Y91. Z18. A200.", "G90 X10. Y5.", "G91 X2.5", "U12.5" }, blocks);
  }

  [TestMethod]
  public void Alarm3000_StopsWithTheLineAndTheMessage()
  {
    var e = Assert.Throws<MacroException>(() => Run("G0 X1.\n#3000=12(NO TOOL)\nG0 X2.\n"));

    Assert.AreEqual(2, e.Line);
    StringAssert.Contains(e.Text, "NO TOOL");
  }

  [TestMethod]
  public void Errors_NameTheProgramAndTheLine()
  {
    var e = Assert.Throws<MacroException>(() => Run("G65 P9010\nM30\nO9010\nGOTO 77\nM99\n"));
    Assert.AreEqual("O9010", e.Program);
    Assert.AreEqual(4, e.Line);
    StringAssert.Contains(e.Message, "N77");

    var missing = Assert.Throws<MacroException>(() => Run("M98 P1234\n"));
    StringAssert.Contains(missing.Message, "O1234");
  }

  [TestMethod]
  public void EndlessLoop_IsAnAlarm()
  {
    var runner = new MacroRunner(MacroLibrary.FromText("N1 G0 X1.\nGOTO1\n"), MacroLibrary.Empty) { MaxBlocks = 1000 };

    Assert.Throws<MacroException>(() => runner.Run().ToList());
  }

  [TestMethod]
  public void SectionOfAnotherLanguage_IsSkippedWithAWarning()
  {
    var runner = new MacroRunner(MacroLibrary.FromText("G0 Z1.\n##LANGUAGE X\n  foo(1);\n##LANGUAGE NATIVE\nG43 H1\n"), MacroLibrary.Empty);

    CollectionAssert.AreEqual(new[] { "G0 Z1.", "G43 H1" }, runner.Run().Select(b => b.Text).ToArray());
    Assert.HasCount(1, runner.Warnings);
  }

  [TestMethod]
  public void ConfiguredCode_CallsAProgramWithTheWordsOfTheBlock()
  {
    var folder = Folder(("O9010.nc", "O9010\nG0 X#24 Y#25\nG1 Z#26 F#9\nM99\n"));
    var blocks = Run("G100 X10. Y20. Z-5. F300.\nM30\n", folder, new() { ["G100"] = "O9010" });

    CollectionAssert.AreEqual(new[] { "G0 X10. Y20.", "G1 Z-5. F300.", "M30" }, blocks);
  }

  [TestMethod]
  public void MessageStop_IsGivenToTheInterpreter()
  {
    var blocks = new MacroRunner(MacroLibrary.FromText("#3006=1(CHECK PART)\nM30\n"), MacroLibrary.Empty).Run().ToList();

    Assert.AreEqual(MacroBlockKind.MessageStop, blocks[0].Kind);
    Assert.AreEqual("CHECK PART", blocks[0].Text);
  }

  /// <summary>The NC programs for the check in the CAM system: Tests\Macro.</summary>
  private static readonly string TestFolder = Path.GetFullPath(Path.Combine(
    AppContext.BaseDirectory, "..", "..", "..", "..", "Tests", "Macro"));

  [TestMethod]
  public void TestProgram_GivesTheBlocksExpectedInTheCamSystem()
  {
    var folder = MacroLibrary.Load(Path.Combine(TestFolder, "Programs"));
    var blocks = Run(File.ReadAllText(Path.Combine(TestFolder, "macro.nc")), folder);

    // the row of holes, the circle of O9020 (6 holes, R20 around X50 Y50), the subprogram twice
    CollectionAssert.IsSubsetOf(new[] { "G0 X0. Y0.", "G0 X80. Y0.", "G0 X70. Y50.", "G0 X60. Y67.320508", "G1 Z-3. F150." }, blocks);
    // the start point, the row, the circle
    Assert.HasCount(1 + 5 + 6, blocks.Where(b => b.StartsWith("G0 X", StringComparison.Ordinal) && !b.Contains("X100.")).ToList());
    Assert.HasCount(2, blocks.Where(b => b == "G91 G0 X10.").ToList());
    Assert.AreEqual("M30", blocks[^1]);

    var call = Run(File.ReadAllText(Path.Combine(TestFolder, "call_code.nc")), folder, new() { ["G100"] = "O9020" });
    CollectionAssert.IsSubsetOf(new[] { "G1 Z-3. F120.", "G0 X69.318517 Y55.176381" }, call);

    var alarm = Assert.Throws<MacroException>(() => Run(File.ReadAllText(Path.Combine(TestFolder, "alarm.nc"))));
    StringAssert.Contains(alarm.Text, "TOOL NOT MEASURED");
  }

  [TestMethod]
  public void CyclePrograms_DrillFromTheInitialLevel()
  {
    string folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "NewInterpreter", "Programs"));
    if (!Directory.Exists(Path.Combine(folder, "subprog")))
      Assert.Inconclusive($"No cycle programs in {folder}");
    var programs = MacroLibrary.Load(folder);
    Assert.IsEmpty(programs.Problems, string.Join("; ", programs.Problems));

    var drill = Run("G90 G17 G0 X10. Y10. Z50.\nG65 P9081 Z-5. R2. F100.\nM30\n", programs);
    // R, the bottom with the feed, back to the initial level (G98), the mode G90 restored
    CollectionAssert.AreEqual(new[] { "G90 G17 G0 X10. Y10. Z50.", "G0 Z2.", "G1 Z-5. F100.", "G0 G90 Z50.", "G90", "M30" }, drill);

    var peck = Run("G90 G17 G0 X10. Y10. Z50.\nG65 P9083 Z-5. R2. Q2. F100.\nM30\n", programs);
    CollectionAssert.AreEqual(new[]
    {
      "G90 G17 G0 X10. Y10. Z50.", "G0 Z2.",
      "G1 G91 Z-2. F100.", "G0 G91 Z2.", "G1 G91 Z-4. F100.", "G0 G91 Z4.", "G1 G91 Z-6. F100.", "G0 G91 Z6.",
      "G1 G90 Z-5. F100.", "G0 G90 Z50.", "G90", "M30",
    }, peck);
  }

  [TestMethod]
  public void Cycle_IsCalledAtEveryPointToG80_WithTheRememberedValues()
  {
    var blocks = RunWith("""
      G90 G17 G0 X0. Y0. Z50.
      G98 G81 X10. Y10. Z-5. R2. F100.
      X20.
      Y20. Z-8.
      G80
      G0 X0. Y0.
      M30
      """, CyclePrograms(), DrillCycle());

    string[] retract = ["G0 G90 Z50.", "G90"];
    CollectionAssert.AreEqual(new[]
    {
      "G90 G17 G0 X0. Y0. Z50.",
      "G0 G98 X10. Y10.", "G0 Z2.", "G1 Z-5. F100.", retract[0], retract[1],
      "G0 X20.", "G0 Z2.", "G1 Z-5. F100.", retract[0], retract[1],
      "G0 Y20.", "G0 Z2.", "G1 Z-8. F100.", retract[0], retract[1],
      "G80", "G0 X0. Y0.", "M30",
    }, blocks);
  }

  [TestMethod]
  public void Cycle_TestProgramForTheCamSystem()
  {
    string nc = File.ReadAllText(Path.Combine(TestFolder, "..", "Cycle", "g81_cycle.nc"));
    var blocks = RunWith(nc, CyclePrograms(), DrillCycle());

    // 4 holes; the first three back to the initial level (G98), the last one to R (G99)
    Assert.HasCount(4, blocks.Where(b => b.StartsWith("G1 Z", StringComparison.Ordinal)).ToList());
    Assert.HasCount(3, blocks.Where(b => b == "G0 G90 Z50.").ToList());
    CollectionAssert.AreEqual(new[] { "G0 G99 X40.", "G0 Z2.", "G1 Z-8. F100.", "G0 Z2.", "G80" }, blocks.Skip(blocks.IndexOf("G0 G99 X40.")).Take(5).ToArray());
  }

  [TestMethod]
  public void Cycle_WithoutARequiredValue_IsAnAlarm()
  {
    var e = Assert.Throws<MacroException>(() => RunWith("G0 X0. Y0. Z50.\nG81 X10. Y10. Z-5. F100.\nM30\n", CyclePrograms(), DrillCycle()));
    StringAssert.Contains(e.Text, "R не задан в цикле G81");

    // after G80 the remembered R is forgotten
    var again = Assert.Throws<MacroException>(() =>
      RunWith("G0 X0. Y0. Z50.\nG81 X10. Y10. Z-5. R2. F100.\nG80\nG81 X20. Z-5.\nM30\n", CyclePrograms(), DrillCycle()));
    StringAssert.Contains(again.Text, "строка 4");
  }

  [TestMethod]
  public void Cycle_OutsideG17_IsAnAlarm()
  {
    var e = Assert.Throws<MacroException>(() =>
      RunWith("G18 G0 X0. Y0. Z50.\nG81 X10. Z-5. R2. F100.\nM30\n", CyclePrograms(), DrillCycle()));
    StringAssert.Contains(e.Text, "CYCLE ONLY IN G17");
  }

  [TestMethod]
  public void Cycle_EndsAtG00ToG03_AndABlockWithoutAPointOnlyRemembers()
  {
    var blocks = RunWith("G0 X0. Y0. Z50.\nG81 Z-5. R2. F100.\nX10.\nG1 X30.\nM30\n", CyclePrograms(), DrillCycle());

    // the cycle block without X Y but with Z drills at the current point, as the control does
    Assert.AreEqual("G0 Z2.", blocks[1]);
    Assert.AreEqual("G1 X30.", blocks[^2]);
    Assert.HasCount(2, blocks.Where(b => b == "G1 Z-5. F100.").ToList());
  }

  [TestMethod]
  public void ConfiguredCode_GivesTheValuesToTheVariablesOfTheSettings()
  {
    var folder = Folder(("O9010.nc", "O9010\nG1 Z#5 F#6\nM99\n"));
    var runner = new MacroRunner(MacroLibrary.FromText("G100 Z-5. F300. M8\nM30\n"), folder, new Dictionary<string, MacroCall>
    {
      ["G100"] = new MacroCall("O9010", arguments: [new('Z', 5), new('F', 6)]),
    });

    CollectionAssert.AreEqual(new[] { "G1 Z-5. F300.", "M30" }, runner.Run().Select(b => b.Text).ToArray());
    StringAssert.Contains(runner.Warnings.Single(), "адрес M не передаётся");
  }

  [TestMethod]
  public void ProgramNameOfThePostprocessor_IsSkippedWithItsNumber()
  {
    // the program of the screenshot: the name line of the postprocessor, then G81 called as a program
    const string nc = "%\nNONAME 02\n( GENERATED BY CAM )\nG0 G90 G17 X0. Y40. Z29.3\nG81 Z16.596 R20.4 F200 M8\nG0 X-34.641 Y-20.\nG81\nG80\nM30\n%";
    var runner = new MacroRunner(MacroLibrary.FromText(nc), CyclePrograms(), DrillCycle());

    var blocks = runner.Run().Select(b => b.Text).ToList();

    Assert.IsFalse(blocks.Any(b => b.Contains("NONAME") || b.Contains("02")));
    Assert.HasCount(2, blocks.Where(b => b == "G1 Z16.596 F200.").ToList());
    StringAssert.Contains(runner.Warnings.First(), "NONAME");
  }

  [TestMethod]
  public void CommandWord_IsGivenToTheKernel_OrCallsAProgram()
  {
    var given = new MacroRunner(MacroLibrary.FromText("#1=5.\nT12 WZW\nG0 X#1\nM30\n"), MacroLibrary.Empty) { CommandWords = ["WZW"] };
    CollectionAssert.AreEqual(new[] { "T12 WZW", "G0 X5.", "M30" }, given.Run().Select(b => b.Text).ToArray());

    // an unknown word is skipped with a warning, the program goes on
    var unknown = new MacroRunner(MacroLibrary.FromText("#1=5.\nWZW\nG0 X#1\nM30\n"), MacroLibrary.Empty);
    CollectionAssert.AreEqual(new[] { "G0 X5.", "M30" }, unknown.Run().Select(b => b.Text).ToArray());
    StringAssert.Contains(unknown.Warnings.Single(), "WZW");

    var folder = Folder(("O9006.nc", "O9006\nG0 Z#26\nM99\n"));
    var calls = new Dictionary<string, MacroCall> { ["WZW"] = new MacroCall("O9006") };
    Assert.IsTrue(MacroRunner.IsNeeded(MacroLibrary.FromText("WZW Z100.\nM30\n"), calls.Keys));
    CollectionAssert.AreEqual(new[] { "G0 Z100.", "M30" }, RunWith("WZW Z100.\nM30\n", folder, calls));
  }

  [TestMethod]
  public void IsNeeded_OnlyForProgramsWithMacrosOrCalls()
  {
    Assert.IsFalse(MacroRunner.IsNeeded(MacroLibrary.FromText("O1\nG0 X10. Y10.\nG81 Z-5. R2.\nM30\n"), []));
    Assert.IsTrue(MacroRunner.IsNeeded(MacroLibrary.FromText("G0 X#1\n"), []));
    Assert.IsTrue(MacroRunner.IsNeeded(MacroLibrary.FromText("M98 P10\n"), []));
    Assert.IsTrue(MacroRunner.IsNeeded(MacroLibrary.FromText("G100 X1.\n"), ["G100"]));
  }
}
