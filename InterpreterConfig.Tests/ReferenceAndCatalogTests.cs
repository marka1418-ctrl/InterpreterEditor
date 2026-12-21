using InterpreterConfig;

namespace InterpreterConfig.Tests;

[TestClass]
public sealed class ReferenceAndCatalogTests
{
  /// <summary>The interpreter of this repository, built by <c>dotnet build</c> of NewInterpreter.</summary>
  private static readonly string BuiltSnci = Path.GetFullPath(Path.Combine(
    AppContext.BaseDirectory, "..", "..", "..", "..", "NewInterpreter", "bin", "Debug", "NewInterpreter.snci"));

  /// <summary>The reference files of the editor (InterpreterEditor\References), copied next to the tests.</summary>
  private static readonly string ReferencesFolder = Path.Combine(AppContext.BaseDirectory, ControlReference.FolderName);

  private static readonly Lazy<ControlReference> FanucReference = new(() => ControlReference.Load(Path.Combine(ReferencesFolder, "Fanuc.xml")));

  private static ControlReference Fanuc => FanucReference.Value;

  [TestMethod]
  public void Reference_EveryFileOfTheEditorIsValid()
  {
    var errors = new List<string>();
    var references = ControlReference.LoadFolder(ReferencesFolder, errors);
    Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
    CollectionAssert.IsSubsetOf(new[] { "Fanuc", "Sinumerik", "Heidenhain" }, references.Select(r => r.Control).ToArray());
    foreach (ControlReference reference in references)
    {
      Assert.IsNotEmpty(reference.All, reference.Control);
      foreach (ReferenceCode code in reference.All)
      {
        Assert.IsNotEmpty(code.Description, $"{reference.Control} {code.Code}: no description");
        if (code.Group != ControlReference.NoGroup)
          Assert.AreNotEqual("без группы", reference.GroupName(code.Group), $"{reference.Control} {code.Code}");
      }
    }
  }

  [TestMethod]
  public void Reference_Fanuc_KnowsTheManualGroupsAndArguments()
  {
    Assert.AreEqual(1, Fanuc.GroupOf("G01"));
    Assert.AreEqual(9, Fanuc.GroupOf("G81"));
    Assert.AreEqual(16, Fanuc.GroupOf("G68.2"));
    Assert.AreEqual(ControlReference.NoGroup, Fanuc.GroupOf("M3"));
    Assert.AreEqual("Цикл сверления", Fanuc.Find("g81")!.Description);

    // G4: seconds X and U, milliseconds P
    CollectionAssert.AreEqual(new[] { "X", "U", "P" }, Fanuc.ArgumentsOf("G04").Select(a => a.Address).ToArray());
    Assert.AreEqual(ArgumentUnit.Milliseconds, Fanuc.ArgumentsOf("G4")[2].Unit);
    Assert.AreEqual(ArgumentUnit.Number, Fanuc.ArgumentsOf("G81")[0].Unit);
  }

  /// <summary>The macro runner keeps its own modal groups; the reference the editor shows must say the same.</summary>
  [TestMethod]
  public void Reference_Fanuc_GroupsAgreeWithTheMacroRunner()
  {
    foreach (ReferenceCode code in Fanuc.All.Where(c => c.Group > 0))
      Assert.AreEqual(code.Group, InterpreterConfig.Fanuc.Macro.MacroModalGroups.Of(code.Code), code.Code);
    foreach (var (code, group) in InterpreterConfig.Fanuc.Macro.MacroModalGroups.All)
      Assert.AreEqual(group, Fanuc.GroupOf(code), code);
  }

  [TestMethod]
  public void Reference_Sinumerik_HasCyclesWithParametersInTheOrderOfTheCall()
  {
    ControlReference sinumerik = ControlReference.Load(Path.Combine(ReferencesFolder, "Sinumerik.xml"));
    ReferenceCode cycle81 = sinumerik.Find("cycle81")!;
    Assert.IsTrue(cycle81.IsCycle);
    CollectionAssert.AreEqual(new[] { "RTP", "RFP", "SDIS", "DP", "DPR" }, cycle81.Parameters.Select(p => p.Name).ToArray());
    Assert.AreEqual("VARI", sinumerik.Find("CYCLE83")!.Parameters[11].Name);
    Assert.IsEmpty(sinumerik.ArgumentsOf("CYCLE81"), "a cycle has parameters by position, not arguments by address");
    Assert.AreEqual("Циклы сверления и резьбы", sinumerik.GroupName(cycle81.Group));
    Assert.IsFalse(sinumerik.Find("G1")!.IsCycle);
  }

  [TestMethod]
  public void Reference_SaysWhatIsAnAddressAndWhatIsAWord()
  {
    ControlReference heidenhain = ControlReference.Load(Path.Combine(ReferencesFolder, "Heidenhain.xml"));
    Assert.AreEqual(CommandKind.Address, heidenhain.Find("IX")!.Kind);
    Assert.AreEqual(CommandKind.Word, heidenhain.Find("tool  call")!.Kind);
    Assert.AreEqual(CommandKind.Word, heidenhain.Find("DR+")!.Kind);
    Assert.AreEqual(CommandKind.Word, heidenhain.Find("L")!.Kind);
    Assert.IsNull(heidenhain.Find("G1")!.Kind, "a G code is what its letter says");

    ControlReference sinumerik = ControlReference.Load(Path.Combine(ReferencesFolder, "Sinumerik.xml"));
    Assert.AreEqual(CommandKind.Word, sinumerik.Find("ATRANS")!.Kind);
    Assert.AreEqual(CommandKind.Address, sinumerik.Find("CR")!.Kind);
  }

  [TestMethod]
  [DataRow("TOOL CALL", true)]
  [DataRow("CYCL CALL PAT", true)]
  [DataRow("DR+", true)]
  [DataRow("R0", true)]
  [DataRow("TRANS", true)]
  [DataRow("+R", false)]
  [DataRow("TOOL  CALL", false)]
  [DataRow("1L", false)]
  [DataRow("A=B", false)]
  public void Reference_WordNames(string name, bool valid) => Assert.AreEqual(valid, ControlReference.IsWordName(name));

  [TestMethod]
  [DataRow("CYCLE81", true)]
  [DataRow("CYCLE800", true)]
  [DataRow("MCALL", true)]
  [DataRow("G81", false)]
  [DataRow("CYCLE8.1", false)]
  [DataRow("81", false)]
  public void Reference_CycleNames(string name, bool valid) => Assert.AreEqual(valid, ControlReference.IsCycleName(name));

  [TestMethod]
  [DataRow("G", CommandKind.G)]
  [DataRow("m", CommandKind.M)]
  [DataRow("A", CommandKind.Address)]
  [DataRow("X", CommandKind.Address)]
  [DataRow("ATRANS", CommandKind.Word)]
  [DataRow("CR", CommandKind.Word)]
  public void Catalog_AnAxisAndAWordAreOfDifferentKinds(string address, CommandKind kind) =>
    Assert.AreEqual(kind, InterpreterCatalogLoader.KindOf(address));

  [TestMethod]
  public void Catalog_TheInterpreterListsTheCommandsItReadsByItself()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    CollectionAssert.AreEquivalent(new[] { "G65", "G66", "G67" },
      InterpreterCatalogLoader.Load(BuiltSnci).ParsedCommands.Select(p => p.Address).ToArray());
  }

  [TestMethod]
  public void Reference_IsChosenByCncSystem()
  {
    var references = ControlReference.LoadFolder(ReferencesFolder, []);
    Assert.AreEqual("Fanuc", ControlReference.ForSystem(references, "Fanuc (mill)")?.Control);
    Assert.AreEqual("Sinumerik", ControlReference.ForSystem(references, "SINUMERIK 840D sl")?.Control);
    Assert.AreEqual("Heidenhain", ControlReference.ForSystem(references, "Heidenhain TNC620 Mill")?.Control);
    Assert.IsNull(ControlReference.ForSystem(references, "GSK 988"));
    Assert.IsNull(ControlReference.ForSystem(references, null));
  }

  [TestMethod]
  [DataRow("<Reference FormatVersion=\"1\"/>", "строка 1: нет Control")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"2\"/>", "версия формата 2 новее")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Code Name=\"G1\" Group=\"1\"/></Reference>", "G1: группа «1» не описана")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Code Name=\"G1\"/><Code Name=\"G01\"/></Reference>", "код G1 описан дважды")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Code Name=\"#1\"/></Reference>", "«#1» — не код")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Code Name=\"G4\"><Argument Address=\"N\"/></Code></Reference>", "G4: «N» не может быть аргументом")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Code Name=\"G4\"><Argument Address=\"P\" Unit=\"Minutes\"/></Code></Reference>", "неизвестная единица «Minutes»")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Cycle Name=\"G81\"/></Reference>", "«G81» — не имя цикла")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Cycle Name=\"CYCLE81\"><Parameter Name=\"RTP\"/><Parameter Name=\"rtp\"/></Cycle></Reference>", "CYCLE81: параметр rtp описан дважды")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Code Name=\"MCALL\"/><Cycle Name=\"MCALL\"/></Reference>", "MCALL описан дважды")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Address Name=\"I1\"/></Reference>", "«I1» — не адрес")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Word Name=\"A=B\"/></Reference>", "«A=B» — не слово")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Address Name=\"CR\"/><Word Name=\"CR\"/></Reference>", "CR описан дважды")]
  [DataRow("<Reference Control=\"X\" FormatVersion=\"1\"><Word Name=\"TRANS\" Group=\"3\"/></Reference>", "TRANS: группа «3» не описана")]
  public void Reference_ABrokenFileIsRejectedWithItsLine(string xml, string message)
  {
    string folder = Path.Combine(Path.GetTempPath(), "reference-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
      string path = Path.Combine(folder, "Bad.xml");
      File.WriteAllText(path, xml);
      var error = Assert.ThrowsExactly<FormatException>(() => ControlReference.Load(path));
      Assert.Contains(message, error.Message);
      Assert.StartsWith("Bad.xml", error.Message);

      var errors = new List<string>();
      Assert.IsEmpty(ControlReference.LoadFolder(folder, errors));
      Assert.HasCount(1, errors);
    }
    finally
    {
      Directory.Delete(folder, recursive: true);
    }
  }

  [TestMethod]
  public void Catalog_ReadsEveryCommandOfTheBuiltInterpreter()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    InterpreterCatalog catalog = InterpreterCatalogLoader.Load(BuiltSnci);

    Assert.IsEmpty(catalog.Warnings, string.Join("; ", catalog.Warnings));
    var byCode = catalog.Commands.ToDictionary(c => c.Code);
    // one command per code of a register: INTERP gives G0..G3
    foreach (string code in new[] { "G0", "G1", "G2", "G3" })
      Assert.AreEqual("INTERP", byCode[code].Register);

    // a lambda handler is named after the method it calls
    Assert.AreEqual("CmdDwell", byCode["G4"].Handler);    // arguments with the comments of their registers
    CollectionAssert.AreEqual(new[] { "X", "Y", "Z", "R", "Q", "F", "K", "I", "J", "P", "L", "E" },
      byCode["G81"].Parameters.Select(p => p.Address).ToArray());
    Assert.AreEqual("Depth of cut", byCode["G81"].Parameters.Single(p => p.Address == "Q").Description);
    // every word of the reference programs is read by the interpreter
    foreach (string code in new[] { "G17", "G21", "G40", "G41", "G43", "G43.4", "G49", "G53", "G53.1", "G54", "G55",
                                    "G68.2", "G69", "G73", "G80", "G81", "G90", "G94", "M1", "M3", "M5", "M6", "M8",
                                    "M9", "M30", "B", "C", "D", "F", "H", "I", "J", "K", "R", "S", "T", "X", "Y", "Z" })
      Assert.IsTrue(byCode.ContainsKey(code), $"{code} is not read by the interpreter");
    // Q is read only as an argument of the cycle (G73 Q...)
    Assert.IsTrue(byCode["G73"].Parameters.Any(p => p.Address == "Q"));
  }

  [TestMethod]
  public void Catalog_ReadsTheFanucCommandsOfTheInterpreterWithTheirArguments()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    var byCode = InterpreterCatalogLoader.Load(BuiltSnci).Commands.ToDictionary(c => c.Code);

    foreach (string code in new[] { "G10", "G11", "G15", "G16", "G28", "G29", "G33", "G54.1", "G68", "G68.1", "G93" })
      Assert.IsTrue(byCode.ContainsKey(code), $"{code} is not read by the interpreter");
    CollectionAssert.AreEqual(new[] { "X", "Y", "Z", "A", "B", "C" }, byCode["G28"].Parameters.Select(p => p.Address).ToArray());
    CollectionAssert.AreEqual(new[] { "L", "P", "R", "X", "Y", "Z" }, byCode["G10"].Parameters.Select(p => p.Address).ToArray());
    CollectionAssert.AreEqual(new[] { "P" }, byCode["G54.1"].Parameters.Select(p => p.Address).ToArray());
    CollectionAssert.AreEqual(new[] { "X", "Y", "Z", "I", "J", "K", "R" }, byCode["G68"].Parameters.Select(p => p.Address).ToArray());
  }

  [TestMethod]
  public void Catalog_ReadsTheActionsOfTheInterpreter()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    CollectionAssert.AreEqual(
      new[] { "CoolantOn", "CoolantOff", "SpindleStop", "ProgramStop", "OptionalStop", "ProgramEnd",
              "SpindleCW", "SpindleCCW", "SpindleOrient", "CoolantMist", "CoolantThroughTool",
              "LengthCompensationOff", "RadiusCompensationOff", "AxesBrakesAuto", "AxesBrakesOff" },
      InterpreterCatalogLoader.Load(BuiltSnci).Methods.Select(m => m.Address).ToArray());
  }

  [TestMethod]
  public void Catalog_DoesNotLockTheInterpreterDll()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    InterpreterCatalogLoader.Load(BuiltSnci);

    // the build overwrites the DLL while the editor is open
    string dll = Path.Combine(Path.GetDirectoryName(BuiltSnci)!, "NewInterpreter.dll");
    using var stream = new FileStream(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
  }

  [TestMethod]
  public void Interpreter_AddsARegisterForEveryConfiguredCommandItDoesNotRead()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    // a copy of the build with a configuration, so that the build of the repository is not touched
    string folder = Directory.CreateTempSubdirectory("interp-").FullName;
    foreach (string file in Directory.GetFiles(Path.GetDirectoryName(BuiltSnci)!))
      File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
    var configuration = new CommandConfiguration();
    // an own command and a Fanuc code the interpreter does not read, with arguments
    configuration.Set(new CommandSetting
    {
      Code = "M100", Mode = ExecutionMode.DoNothing, Description = "Зажим паллеты",
      Arguments = [new() { Address = "Q", Unit = ArgumentUnit.Number }],
    });
    configuration.Set(new CommandSetting
    {
      Code = "G30", Mode = ExecutionMode.Wait, WaitSeconds = 1,
      Arguments = [new() { Address = "X", Unit = ArgumentUnit.Number }, new() { Address = "Y", Unit = ArgumentUnit.Number }],
    });
    configuration.Set(new CommandSetting { Code = "M8", Mode = ExecutionMode.DoNothing }); // read by the interpreter
    // a Fanuc code executed as a cycle of the interpreter, with an argument the cycle does not have
    configuration.Set(new CommandSetting
    {
      Code = "G83.1", Mode = ExecutionMode.Alias, AliasOf = "G73",
      Arguments = [new() { Address = "Q", Unit = ArgumentUnit.Number }, new() { Address = "D", Unit = ArgumentUnit.Number }],
    });
    // X is an argument of G4 in the interpreter, P is added
    configuration.Set(new CommandSetting
    {
      Code = "G4", Mode = ExecutionMode.Wait, WaitFromArguments = true,
      Arguments = [new() { Address = "X", Unit = ArgumentUnit.Seconds }, new() { Address = "P", Unit = ArgumentUnit.Milliseconds }],
    });
    string snci = Path.Combine(folder, "NewInterpreter.snci");
    configuration.Save(CommandConfiguration.FileNameFor(snci));

    var names = RegisterNamesFromPath(Path.Combine(folder, "NewInterpreter.dll"));

    CollectionAssert.IsSubsetOf(new[] { "Added M100", "Added G30" }, names);
    CollectionAssert.DoesNotContain(names, "Added M8");
    Assert.HasCount(1, names.Where(n => n == "Arg G4 P"));
    CollectionAssert.IsSubsetOf(new[] { "Arg M100 Q", "Arg G30 X", "Arg G30 Y" }, names);
    Assert.DoesNotContain("Arg G4 X", names, "X of G4 is read by the interpreter: no second register");
    // G83.1 gets its register; Q is the Q of G73, only D is new
    CollectionAssert.Contains(names, "Added G83.1");
    CollectionAssert.Contains(names, "Arg G83.1 D");
    Assert.DoesNotContain("Arg G83.1 Q", names, "Q of G83.1 is the Q of the cycle G73");
    // the editor does not count them as commands of the interpreter
    var catalog = InterpreterCatalogLoader.Load(snci);
    Assert.IsFalse(catalog.Commands.Any(c => c.Code is "M100" or "G30"));
  }

  /// <summary>Creates the registers of an interpreter loaded from its path, as the CAM system loads it.</summary>
  private static List<string> RegisterNamesFromPath(string dllPath)
  {
    const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
    var context = new InterpreterCatalogLoader.InterpreterLoadContext(dllPath);
    try
    {
      Type entry = context.LoadFromAssemblyPath(dllPath).GetType("STNCInterpreter.Interpreter", throwOnError: true)!;
      object interpreter = entry.GetMethod("NCT_GetInterface")!.Invoke(null, null)!;
      Type? type = interpreter.GetType();
      while (type != null && type.GetMethod("CreateRegisters", any | System.Reflection.BindingFlags.DeclaredOnly, []) is not { } create)
        type = type.BaseType;
      type!.GetMethod("CreateRegisters", any | System.Reflection.BindingFlags.DeclaredOnly, [])!.Invoke(interpreter, null);

      object registers = interpreter.GetType().GetField("_registers", any)?.GetValue(interpreter)
                         ?? interpreter.GetType().BaseType!.GetField("_registers", any)!.GetValue(interpreter)!;
      int count = (int)registers.GetType().GetProperty("Count")!.GetValue(registers)!;
      var item = registers.GetType().GetProperties().First(p => p.GetIndexParameters() is [{ ParameterType: var t }] && t == typeof(int));
      return Enumerable.Range(0, count)
        .Select(i => item.GetValue(registers, [i])!)
        .Select(r => (string)r.GetType().GetProperty("Name")!.GetValue(r)!)
        .ToList();
    }
    finally
    {
      context.Unload();
    }
  }

  [TestMethod]
  public void Configuration_TheEditorAndTheInterpreterUseTheSameFile()
  {
    string folder = Path.GetDirectoryName(BuiltSnci)!;
    Assert.AreEqual(CommandConfiguration.FileNameFor(BuiltSnci),
                    CommandConfiguration.FileNameFor(Path.Combine(folder, "NewInterpreter.dll")));
  }

  [TestMethod]
  public void Catalog_EveryGAndMCodeOfTheInterpreterIsInTheFanucTable()
  {
    if (!File.Exists(BuiltSnci))
      Assert.Inconclusive($"Build NewInterpreter first: {BuiltSnci}");

    var missing = InterpreterCatalogLoader.Load(BuiltSnci).Commands
      .Where(c => c.Kind is CommandKind.G or CommandKind.M && Fanuc.Find(c.Code) == null)
      .Select(c => c.Code)
      .ToList();

    Assert.IsEmpty(missing, "no description: " + string.Join(" ", missing));
  }
}
