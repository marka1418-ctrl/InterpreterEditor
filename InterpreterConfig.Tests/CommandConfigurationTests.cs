using InterpreterConfig;

namespace InterpreterConfig.Tests;

[TestClass]
public sealed class CommandConfigurationTests
{
  public TestContext TestContext { get; set; } = null!;

  private string TempFile(string text = "")
  {
    string path = Path.Combine(Path.GetTempPath(), $"cfg-{Guid.NewGuid():N}.commands.xml");
    if (text.Length > 0)
      File.WriteAllText(path, text);
    return path;
  }

  [TestMethod]
  public void SaveThenLoad_KeepsEverySetting()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting { Code = "M8", Mode = ExecutionMode.DoNothing });
    configuration.Set(new CommandSetting { Code = "G4", Mode = ExecutionMode.Wait, WaitSeconds = 0.25 });
    configuration.Set(new CommandSetting { Code = "M6", Mode = ExecutionMode.CallProgram, Program = "O9006" });
    configuration.Set(new CommandSetting { Code = "M19", Mode = ExecutionMode.CallMethod, Method = "SpindleStop" });
    string path = TempFile();

    configuration.Save(path);
    CommandConfiguration loaded = CommandConfiguration.Load(path);

    Assert.AreEqual(ExecutionMode.DoNothing, loaded.Find("M8")!.Mode);
    Assert.AreEqual(0.25, loaded.Find("G4")!.WaitSeconds);
    Assert.AreEqual("O9006", loaded.Find("M6")!.Program);
    Assert.AreEqual("SpindleStop", loaded.Find("M19")!.Method);
    CollectionAssert.AreEqual(new[] { "G4", "M6", "M8", "M19" }, loaded.Settings.Select(s => s.Code).ToArray());
  }

  [TestMethod]
  public void SaveThenLoad_KeepsTheCallOfACycle()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting
    {
      Code = "G81", Mode = ExecutionMode.CallProgram, Program = "O9081", CallAsCycle = true,
      Arguments =
      [
        new() { Address = "Z", Variable = 26, Required = true, Modal = true },
        new() { Address = "R", Variable = 18, Required = true, Modal = true },
        new() { Address = "F", Variable = 9, Modal = true },
        new() { Address = "K" },
      ],
    });
    string path = TempFile();

    configuration.Save(path);
    CommandSetting loaded = CommandConfiguration.Load(path).Find("G81")!;

    Assert.IsTrue(loaded.CallAsCycle);
    Assert.AreEqual(18, loaded.Arguments[1].Variable);
    Assert.IsTrue(loaded.Arguments[1].Required);
    Assert.IsTrue(loaded.Arguments[2].Modal);
    Assert.IsFalse(loaded.Arguments[2].Required);
    Assert.IsNull(loaded.Arguments[3].Variable);
    string text = File.ReadAllText(path);
    StringAssert.Contains(text, "<Argument Address=\"R\" Unit=\"Number\" Variable=\"18\" Required=\"true\" Modal=\"true\" />");
    StringAssert.Contains(text, "<Execution Mode=\"CallProgram\" Program=\"O9081\" Call=\"Cycle\" />");
  }

  [TestMethod]
  public void Validate_TheCallSettingsOfArguments()
  {
    CommandSetting Call(params CommandArgument[] arguments) => new()
    {
      Code = "G81", Mode = ExecutionMode.CallProgram, Program = "O9081", Arguments = [.. arguments],
    };

    Assert.IsNull(Call(new CommandArgument { Address = "R", Variable = 18, Required = true }).Validate());
    StringAssert.Contains(Call(new CommandArgument { Address = "R", Variable = 34 }).Validate(), "#1…#33");
    StringAssert.Contains(Call(new CommandArgument { Address = "R", Variable = 18 }, new CommandArgument { Address = "Q", Variable = 18 }).Validate(), "same variable #18");
    StringAssert.Contains(Call(new CommandArgument { Address = "R", Modal = true }).Validate(), "not called as a cycle");
    var dwell = new CommandSetting { Code = "G4", Mode = ExecutionMode.Wait, WaitSeconds = 1, Arguments = [new() { Address = "P", Variable = 16 }] };
    StringAssert.Contains(dwell.Validate(), "only for the call of a program");
  }

  [TestMethod]
  public void SaveThenLoad_KeepsTheCommandToExecuteAs()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting
    {
      Code = "G83.1", Mode = ExecutionMode.Alias, AliasOf = "G73",
      Arguments = [new() { Address = "D", Unit = ArgumentUnit.Number }],
    });
    string path = TempFile();

    configuration.Save(path);
    CommandSetting loaded = CommandConfiguration.Load(path).Find("G83.1")!;

    Assert.AreEqual(ExecutionMode.Alias, loaded.Mode);
    Assert.AreEqual("G73", loaded.AliasOf);
    StringAssert.Contains(File.ReadAllText(path), "<Execution Mode=\"Alias\" Command=\"G73\" />");
  }

  [TestMethod]
  public void SaveThenLoad_KeepsTheLogicFile()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting
    {
      Code = "G4", Mode = ExecutionMode.Logic, LogicFile = @"Logic\G4.logic",
      Arguments = [new() { Address = "X", Unit = ArgumentUnit.Seconds }],
    });
    string path = TempFile();

    configuration.Save(path);
    CommandSetting loaded = CommandConfiguration.Load(path).Find("G4")!;

    Assert.AreEqual(ExecutionMode.Logic, loaded.Mode);
    Assert.AreEqual(@"Logic\G4.logic", loaded.LogicFile);
    StringAssert.Contains(File.ReadAllText(path), "<Execution Mode=\"Logic\" File=\"Logic\\G4.logic\" />");
    Assert.AreEqual(Path.Combine(Path.GetDirectoryName(path)!, "Logic", "G4.logic"), CommandConfiguration.LogicPath(path, loaded));
  }

  [TestMethod]
  public void SaveThenLoad_KeepsTheDescriptionOfAnAddedCommand()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting { Code = "M100", Mode = ExecutionMode.DoNothing, Description = "Зажим паллеты" });
    configuration.Set(new CommandSetting { Code = "M8", Mode = ExecutionMode.DoNothing });
    string path = TempFile();

    configuration.Save(path);
    CommandConfiguration loaded = CommandConfiguration.Load(path);

    Assert.AreEqual("Зажим паллеты", loaded.Find("M100")!.Description);
    Assert.AreEqual("", loaded.Find("M8")!.Description);
    Assert.DoesNotContain("Description=\"\"", File.ReadAllText(path), "an empty description is not written");
  }

  [TestMethod]
  public void SaveThenLoad_KeepsArgumentsAndTheDwellFromArguments()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting
    {
      Code = "G4",
      Mode = ExecutionMode.Wait,
      WaitFromArguments = true,
      Arguments =
      [
        new() { Address = "X", Unit = ArgumentUnit.Seconds },
        new() { Address = "P", Unit = ArgumentUnit.Milliseconds, Description = "время паузы, мс" },
      ],
    });
    // only the arguments differ: stored without an execution
    configuration.Set(new CommandSetting { Code = "G81", Arguments = [new() { Address = "Q", Unit = ArgumentUnit.Number }] });
    string path = TempFile();

    configuration.Save(path);
    CommandConfiguration loaded = CommandConfiguration.Load(path);

    CommandSetting g4 = loaded.Find("G4")!;
    Assert.IsTrue(g4.WaitFromArguments);
    CollectionAssert.AreEqual(new[] { "X", "P" }, g4.Arguments.Select(a => a.Address).ToArray());
    Assert.AreEqual(ArgumentUnit.Milliseconds, g4.Arguments[1].Unit);
    Assert.AreEqual("время паузы, мс", g4.Arguments[1].Description);
    Assert.AreEqual(ExecutionMode.Standard, loaded.Find("G81")!.Mode);
    Assert.DoesNotContain("Seconds=", File.ReadAllText(path), "a dwell from the arguments has no fixed time");
  }

  [TestMethod]
  [DataRow(ArgumentUnit.Seconds, "1.5", 1.5, false)]
  [DataRow(ArgumentUnit.Seconds, "1000", 1.0, false)]   // without a point: thousandths
  [DataRow(ArgumentUnit.Seconds, "1", 0.001, false)]
  [DataRow(ArgumentUnit.Milliseconds, "1500", 1.5, false)]
  [DataRow(ArgumentUnit.Milliseconds, "1.5", 0.0015, true)] // a point in milliseconds is an error of the program
  public void ToSeconds_FollowsTheFanucRules(ArgumentUnit unit, string text, double seconds, bool pointNotAllowed)
  {
    Assert.AreEqual(seconds, CommandArgument.ToSeconds(unit, text, out bool point)!.Value, 1e-12);
    Assert.AreEqual(pointNotAllowed, point);
  }

  [TestMethod]
  public void Save_WritesOnlyDifferences()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting { Code = "G1", Mode = ExecutionMode.DoNothing });
    configuration.Set(new CommandSetting { Code = "G1", Mode = ExecutionMode.Standard });
    string path = TempFile();

    configuration.Save(path);

    Assert.DoesNotContain("<Command", File.ReadAllText(path), "a standard command must not be written");
  }

  [TestMethod]
  public void Save_UsesInvariantNumbersAndCrLf()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting { Code = "G4", Mode = ExecutionMode.Wait, WaitSeconds = 1.5 });
    string path = TempFile();

    configuration.Save(path);
    string text = File.ReadAllText(path);

    StringAssert.Contains(text, "Seconds=\"1.5\"");
    StringAssert.Contains(text, "\r\n");
    Assert.AreNotEqual(0xEF, File.ReadAllBytes(path)[0], "no byte order mark");
  }

  [TestMethod]
  public void Save_RefusesIncompleteSetting()
  {
    var configuration = new CommandConfiguration();
    configuration.Set(new CommandSetting { Code = "M6", Mode = ExecutionMode.CallProgram });

    Assert.ThrowsExactly<InvalidOperationException>(() => configuration.Save(TempFile()));
  }

  [TestMethod]
  [DataRow("<InterpreterConfiguration FormatVersion=\"2\" />", "version 2")]
  [DataRow("<Other FormatVersion=\"1\" />", "root element")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G1\"><Execution Mode=\"Bogus\" /></Command></InterpreterConfiguration>", "Bogus")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G1\" /></InterpreterConfiguration>", "<Execution>")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Execution Mode=\"Wait\" Seconds=\"0,5\" /></Command></InterpreterConfiguration>", "point")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Execution Mode=\"Wait\" Seconds=\"0\" /></Command></InterpreterConfiguration>", "greater than zero")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G1\"><Execution Mode=\"DoNothing\" /></Command><Command Code=\"g01\"><Execution Mode=\"DoNothing\" /></Command></InterpreterConfiguration>", "twice")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Extra /></InterpreterConfiguration>", "Unknown element")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G1\"><Execution Mode=\"Standard\" /></Command></InterpreterConfiguration>", "absence")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Argument Address=\"P\" Unit=\"Minutes\" /></Command></InterpreterConfiguration>", "Minutes")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Argument Address=\"P\" Unit=\"Number\" /><Argument Address=\"P\" Unit=\"Number\" /></Command></InterpreterConfiguration>", "twice")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Argument Address=\"N\" Unit=\"Number\" /></Command></InterpreterConfiguration>", "not an argument address")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Argument Address=\"P\" Unit=\"Number\" /><Execution Mode=\"Wait\" Time=\"FromArguments\" /></Command></InterpreterConfiguration>", "no argument is a time")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Argument Address=\"P\" Unit=\"Milliseconds\" /><Execution Mode=\"Wait\" Time=\"FromArguments\" Seconds=\"1\" /></Command></InterpreterConfiguration>", "not both")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Execution Mode=\"Wait\" Seconds=\"1\" /><Argument Address=\"P\" Unit=\"Number\" /></Command></InterpreterConfiguration>", "before <Execution>")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Execution Mode=\"Logic\" /></Command></InterpreterConfiguration>", "attribute File")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G83.1\"><Execution Mode=\"Alias\" /></Command></InterpreterConfiguration>", "attribute Command")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G83.1\"><Execution Mode=\"Alias\" Command=\"g83.10\" /></Command></InterpreterConfiguration>", "as itself")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G83.1\"><Execution Mode=\"Alias\" Command=\"G7X\" /></Command></InterpreterConfiguration>", "code with a number")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Execution Mode=\"Logic\" File=\"..\\G4.logic\" /></Command></InterpreterConfiguration>", "inside the folder")]
  [DataRow("<InterpreterConfiguration FormatVersion=\"1\"><Command Code=\"G4\"><Execution Mode=\"Logic\" File=\"C:\\G4.logic\" /></Command></InterpreterConfiguration>", "inside the folder")]
  public void Load_RejectsBadFileWithReason(string xml, string reason)
  {
    var error = Assert.ThrowsExactly<FormatException>(() => CommandConfiguration.Load(TempFile(xml)));
    StringAssert.Contains(error.Message, reason);
  }

  [TestMethod]
  public void Load_ReportsLine()
  {
    string xml = "<InterpreterConfiguration FormatVersion=\"1\">\n<Command Code=\"G1\">\n<Execution Mode=\"Bogus\" />\n</Command>\n</InterpreterConfiguration>";

    var error = Assert.ThrowsExactly<FormatException>(() => CommandConfiguration.Load(TempFile(xml)));

    StringAssert.StartsWith(error.Message, "Line 3:");
  }

  [TestMethod]
  public void FileNameFor_IsNextToSnci() =>
    Assert.AreEqual(Path.Combine(@"D:\x", "Fanuc.commands.xml"), CommandConfiguration.FileNameFor(@"D:\x\Fanuc.snci"));
}
