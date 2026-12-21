using InterpreterConfig;

namespace STNCInterpreter
{
  /// <summary>An action a command can be given in the editor ("Действие").</summary>
  /// <param name="Name">Name stored in the configuration file; never changes.</param>
  /// <param name="Description">What the action does, shown in the editor.</param>
  public sealed record CallableMethodInfo(string Name, string Description);

  /// <summary>
  /// Executes the commands as the configuration file next to the DLL says (<c>&lt;name&gt;.commands.xml</c>, written by
  /// the editor): a command without a setting runs the handler of the base interpreter, a command with one is executed
  /// by its mode instead.
  /// </summary>
  public partial class NCInterpreter
  {
    /// <summary>The actions the editor offers; the names are stored in the configuration file.</summary>
    public static IReadOnlyList<CallableMethodInfo> CallableMethods { get; } =
    [
      new("CoolantOn", "Охлаждение включить"),
      new("CoolantOff", "Охлаждение выключить"),
      new("SpindleStop", "Останов шпинделя"),
      new("ProgramStop", "Останов программы"),
      new("OptionalStop", "Останов по выбору"),
      new("ProgramEnd", "Конец программы"),
      new("SpindleCW", "Шпиндель по часовой (обороты из S)"),
      new("SpindleCCW", "Шпиндель против часовой (обороты из S)"),
      new("SpindleOrient", "Ориентация шпинделя"),
      new("CoolantMist", "Охлаждение туманом"),
      new("CoolantThroughTool", "Охлаждение через инструмент"),
      new("LengthCompensationOff", "Отмена коррекции на длину"),
      new("RadiusCompensationOff", "Отмена коррекции на радиус"),
      new("AxesBrakesAuto", "Тормоза осей — автоматически"),
      new("AxesBrakesOff", "Тормоза осей — выключить"),
    ];

    /// <summary>The configuration, or <c>null</c> when there is no file or it cannot be read.</summary>
    private CommandConfiguration _configuration;
    /// <summary>Whether the file was read: the registers are created before the interpreter is initialized.</summary>
    private bool _configurationRead;
    /// <summary>Path of the file, or <c>null</c> when the DLL was loaded without a path (by the editor).</summary>
    private string _configurationPath;
    /// <summary>Why the file was not read, reported when the interpreter is initialized.</summary>
    private string _configurationError;
    /// <summary>Configured commands the interpreter got registers for, reported when it is initialized.</summary>
    private readonly List<string> _addedCommands = [];
    /// <summary>Configured commands that cannot be added, reported when the interpreter is initialized.</summary>
    private readonly List<string> _skippedCommands = [];

    /// <summary>Prefix of the name of a register created for an argument added to a command (<c>Arg G4 P</c>).</summary>
    private const string ArgumentRegisterPrefix = "Arg ";
    /// <summary>
    /// Type of the queued command of a setting that needs the arguments of its block: a dwell with the time from the
    /// arguments, the logic of the user.
    /// </summary>
    private const nint ConfiguredBlockCommand = 1001;

    /// <summary>An argument added to a command: read as <see cref="Name"/> while <see cref="Command"/> is in the block.</summary>
    /// <remarks><see cref="Value"/> is <c>null</c> for a command word (<c>WZW</c>): its register has no value.</remarks>
    private sealed record AddedArgument(Register Command, double? Value, string Address, string Name);

    /// <summary>Arguments added to commands, for <see cref="DefineCustomRegister"/>.</summary>
    private readonly List<AddedArgument> _addedArguments = [];
    /// <summary>Argument registers of configured commands: register name → command and address it gives.</summary>
    private readonly Dictionary<string, List<(string Code, string Address)>> _argumentRegisters = new(StringComparer.Ordinal);
    /// <summary>Arguments read in the current block: command → address → the value as written.</summary>
    private readonly Dictionary<string, Dictionary<string, string>> _blockArguments = new(StringComparer.Ordinal);
    /// <summary>Settings waiting for the arguments of their block.</summary>
    private readonly Queue<CommandSetting> _pendingCommands = new();
    /// <summary>The logic of commands read from their files: command → logic.</summary>
    private readonly Dictionary<string, CommandLogic> _logics = new(StringComparer.Ordinal);
    /// <summary>Logic files that cannot be read: their commands run as in the base interpreter.</summary>
    private readonly List<string> _logicErrors = [];

    /// <summary>
    /// A command executed as another one: its value is replaced by <see cref="TargetValue"/> and the handler of
    /// <see cref="Target"/> runs; its arguments are read as those of the target.
    /// </summary>
    private sealed record AliasRoute(string Code, Register Command, double? Value, Register Target, double TargetValue,
                                     Dictionary<string, string> Parameters);

    /// <summary>Commands executed as other commands: command → route.</summary>
    private readonly Dictionary<string, AliasRoute> _aliases = new(StringComparer.Ordinal);
    /// <summary>Commands that cannot be executed as the command they name, reported when the interpreter is initialized.</summary>
    private readonly List<string> _aliasErrors = [];

    partial void AddCustomRegisters()
    {
      AddFanucRegisters();
      ReadConfiguration();
      AddConfiguredCommands();
      AddConfiguredArguments();
      AddAliases();
    }

    partial void DefineCustomRegister(string address, ref int index)
    {
      // an added argument is read only in a block with its command: P of G4 is the dwell, P of M98 the subprogram
      foreach (AddedArgument argument in _addedArguments)
      {
        if (argument.Address == address && Commands.IsActive(argument.Command, value => argument.Value is not { } v || value == v))
        {
          index = _registers.ItemByName(argument.Name)?.Index ?? -1;
          return;
        }
      }

      // the arguments of a command executed as another one are those of the other one: X of G83.1 is X of G73,
      // although the register of G73 is not in the block
      foreach (AliasRoute alias in _aliases.Values)
      {
        if (alias.Parameters.TryGetValue(address, out string name) && Commands.IsActive(alias.Command, value => alias.Value is not { } v || value == v))
        {
          index = _registers.ItemByName(name)?.Index ?? -1;
          return;
        }
      }

      DefineFanucRegister(address, ref index);
    }

    partial void ExecuteCustomCommand(IntPtr execParam)
    {
      if (ExecuteMacroCommand(execParam) || ExecuteFanucCommand(execParam))
        return;
      if (execParam != ConfiguredBlockCommand || !_pendingCommands.TryDequeue(out CommandSetting setting))
        return;

      if (setting.Mode == ExecutionMode.Logic)
        ExecuteLogic(setting);
      else
        ExecuteWaitFromArguments(setting);
    }

    partial void InitializeCustom()
    {
      ReadFanucSettings();
      ReadConfiguration();
      ReportConfiguration();
    }

    private void ReadConfiguration()
    {
      if (_configurationRead)
        return;

      _configurationRead = true;
      string location = typeof(NCInterpreter).Assembly.Location;
      if (string.IsNullOrEmpty(location))
        return; // loaded from memory by the editor to read its commands

      _configurationPath = CommandConfiguration.FileNameFor(location);
      if (!File.Exists(_configurationPath))
        return;

      try
      {
        _configuration = CommandConfiguration.Load(_configurationPath);
      }
      catch (Exception ex) when (ex is FormatException or System.Xml.XmlException or IOException or UnauthorizedAccessException)
      {
        _configurationError = ex.Message;
        return;
      }

      ReadLogics();
    }

    /// <summary>Reads the logic files the configuration names; a command whose file cannot be read runs as in the base interpreter.</summary>
    private void ReadLogics()
    {
      _logics.Clear();
      _logicErrors.Clear();
      foreach (CommandSetting setting in _configuration.Settings.Where(s => s.Mode == ExecutionMode.Logic))
      {
        string path = CommandConfiguration.LogicPath(_configurationPath, setting);
        try
        {
          CommandLogic logic = CommandLogic.Parse(File.ReadAllText(path));
          if (logic.Check(setting.Arguments, CallableMethods.Select(m => m.Name).ToList()) is { } problem)
            _logicErrors.Add($"{setting.Code}: логика не выполняется, команда выполняется стандартно. {path}: {problem}");
          else
            _logics[setting.Code] = logic;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
          _logicErrors.Add($"{setting.Code}: логика не прочитана, команда выполняется стандартно. {path}: {ex.Message}");
        }
      }

      _preprocess = null;
      if (_configuration.PreprocessPath(_configurationPath) is { } preprocessPath)
      {
        try
        {
          CommandLogic logic = CommandLogic.Parse(File.ReadAllText(preprocessPath));
          if (logic.CheckPreprocess() is { } problem)
            _logicErrors.Add($"Предобработка кадров не выполняется. {preprocessPath}: {problem}");
          else
            _preprocess = logic;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
          _logicErrors.Add($"Предобработка кадров не прочитана и не выполняется. {preprocessPath}: {ex.Message}");
        }
      }
    }

    /// <summary>
    /// Creates a register for every configured G or M code no register of the interpreter reads, so that the CAM
    /// system reads it and its execution comes from the configuration.
    /// </summary>
    private void AddConfiguredCommands()
    {
      _addedCommands.Clear();
      _skippedCommands.Clear();
      if (_configuration == null || _registers == null)
        return;

      var read = new HashSet<string>(StringComparer.Ordinal);
      for (int i = 0; i < _registers.Count; i++)
      {
        if (_registers[i] is not Register register || string.IsNullOrEmpty(register.Addr))
          continue;

        if (register.Count == 0)
          read.Add(CommandCode.OfRegister(register.Addr, false, 0));
        for (int v = 0; v < register.Count; v++)
          read.Add(CommandCode.OfRegister(register.Addr, true, register[v]));
      }

      foreach (CommandSetting setting in _configuration.Settings)
      {
        if (read.Contains(setting.Code))
          continue;

        var (address, value) = CommandCode.Split(setting.Code);
        string name = CommandConfiguration.AddedRegisterPrefix + setting.Code;
        string comment = setting.Description.Length > 0 ? setting.Description : setting.Code;
        if (value == null && CommandCode.IsWord(setting.Code))
        {
          // a command word of the machine (WZW): read as a whole word without a value, like STOPRE
          _registers.AddRegister(setting.Code, "", name, comment,
            TNCSign.sgnMinus, TNCPoint.pntPoint, 5, 3, false, false,
            TNCValueAvailType.vatOnlyAddr, null, false, _ => { }); // executed in CanExecuteRegisterCommand
          _addedCommands.Add(setting.Code);
          continue;
        }
        if (value is not { } number || address is not ("G" or "M"))
        {
          _skippedCommands.Add(setting.Code);
          continue;
        }

        // no handler: the execution is decided in CanExecuteRegisterCommand
        if (address == "G")
          _registers.AddPrepFunction("G", name, comment, [number], null);
        else
          _registers.AddAuxFunction("M", name, comment, [number], null);
        _addedCommands.Add(setting.Code);
      }
    }

    /// <summary>
    /// For every configured command with arguments: notes its argument registers and creates a register for every
    /// argument the interpreter does not read with the command.
    /// </summary>
    private void AddConfiguredArguments()
    {
      _addedArguments.Clear();
      _argumentRegisters.Clear();
      if (_configuration == null || _registers == null)
        return;

      foreach (CommandSetting setting in _configuration.Settings.Where(s => s.Arguments.Count > 0))
      {
        if (FindCommandRegister(setting.Code) is not { } found)
          continue; // not read: reported with the commands
        var (command, number) = found;

        // a command executed as another one has the arguments of the other one
        string owner = command.Name;
        var (targetAddress, targetValue) = CommandCode.Split(setting.AliasOf);
        if (setting.Mode == ExecutionMode.Alias && targetValue is { } targetNumber
            && FindCommandRegister(targetAddress, targetNumber) is { } target)
          owner = target.Name;
        var known = CommandRegisters.FirstOrDefault(r => r.Register == owner)?.Parameters ?? [];
        foreach (CommandArgument argument in setting.Arguments)
        {
          string name = known.FirstOrDefault(p => p.Address == argument.Address)?.Register
                        ?? $"{ArgumentRegisterPrefix}{setting.Code} {argument.Address}";
          if (name.StartsWith(ArgumentRegisterPrefix, StringComparison.Ordinal))
          {
            string comment = argument.Description.Length > 0 ? argument.Description : $"{setting.Code} {argument.Address}";
            _registers.AddRegister("", "", name, comment,
              TNCSign.sgnMinus, TNCPoint.pntPoint, 5, 3, false, false,
              TNCValueAvailType.vatValue, null, false, _ => { }); // the value is taken in CanExecuteRegisterCommand
            _addedArguments.Add(new AddedArgument(command, number, argument.Address, name));
          }

          if (!_argumentRegisters.TryGetValue(name, out var owners))
            _argumentRegisters[name] = owners = [];
          owners.Add((setting.Code, argument.Address));
        }
      }
    }

    /// <summary>Finds for every command executed as another one the register it reads and the register of the other one.</summary>
    private void AddAliases()
    {
      _aliases.Clear();
      _aliasErrors.Clear();
      if (_configuration == null || _registers == null)
        return;

      foreach (CommandSetting setting in _configuration.Settings.Where(s => s.Mode == ExecutionMode.Alias))
      {
        var (targetAddress, targetValue) = CommandCode.Split(setting.AliasOf);
        if (FindCommandRegister(setting.Code) is not { } found)
          continue; // not read: reported with the commands
        var (command, number) = found;

        if (targetValue is not { } targetNumber || FindCommandRegister(targetAddress, targetNumber) is not { } target)
        {
          _aliasErrors.Add($"{setting.Code}: интерпретатор не читает {setting.AliasOf}, команда выполняется стандартно.");
          continue;
        }

        if (target.CommandHandler == null)
        {
          _aliasErrors.Add($"{setting.Code}: у {setting.AliasOf} нет обработчика в интерпретаторе, выполнять её нечем.");
          continue;
        }

        var parameters = (CommandRegisters.FirstOrDefault(r => r.Register == target.Name)?.Parameters ?? [])
          .ToDictionary(p => p.Address, p => p.Register, StringComparer.Ordinal);
        _aliases[setting.Code] = new AliasRoute(setting.Code, command, number, target, targetNumber, parameters);
      }
    }

    /// <summary>
    /// The register that reads a command and its value: <c>G4</c> — the register of G with 4, a command word
    /// (<c>WZW</c>) — its register without a value; <c>null</c> when no register reads it.
    /// </summary>
    private (Register Register, double? Value)? FindCommandRegister(string code)
    {
      var (address, value) = CommandCode.Split(code);
      if (value is { } number)
        return FindCommandRegister(address, number) is { } register ? (register, number) : null;
      for (int i = 0; i < _registers.Count; i++)
      {
        if (_registers[i] is Register register && register.Addr == address && register.Count == 0 && CommandCode.IsWord(address))
          return (register, null);
      }
      return null;
    }

    /// <summary>The register that reads a command (<c>G</c> with the value 4), or <c>null</c>.</summary>
    private Register FindCommandRegister(string address, double value)
    {
      for (int i = 0; i < _registers.Count; i++)
      {
        if (_registers[i] is not Register register || register.Addr != address)
          continue;

        for (int v = 0; v < register.Count; v++)
        {
          if (register[v] == value)
            return register;
        }
      }

      return null;
    }

    /// <summary>Notes the value of an argument of a configured command read in the block.</summary>
    private void NoteArgument(INCT_BaseReg register)
    {
      if (!_argumentRegisters.TryGetValue(register.Name, out var owners))
        return;

      string text = string.IsNullOrEmpty(register.Str)
        ? register.Flt.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
        : register.Str;
      foreach (var (code, address) in owners)
      {
        if (!_blockArguments.TryGetValue(code, out var values))
          _blockArguments[code] = values = new(StringComparer.Ordinal);
        values[address] = text;
      }
    }

    /// <summary>A dwell for the first time argument written in the block, converted by the rules of Fanuc.</summary>
    private void ExecuteWaitFromArguments(CommandSetting setting)
    {
      var values = _blockArguments.GetValueOrDefault(setting.Code);
      _blockArguments.Remove(setting.Code);
      foreach (CommandArgument argument in setting.Arguments.Where(a => a.IsTime))
      {
        if (values == null || !values.TryGetValue(argument.Address, out string text))
          continue;

        double? seconds = CommandArgument.ToSeconds(argument.Unit, text, out bool pointNotAllowed);
        if (pointNotAllowed)
          Notify($"{setting.Code} {argument.Address}{text}: время в миллисекундах пишется без точки.", TNCMessageType.nmtWarning);
        if (seconds is > 0)
          CLD.AddDelay(seconds.Value);
        return;
      }

      string addresses = string.Join(", ", setting.Arguments.Where(a => a.IsTime).Select(a => a.Address));
      Notify($"{setting.Code}: в кадре нет времени паузы ({addresses}).", TNCMessageType.nmtWarning);
    }

    /// <summary>Executes the logic of a command with the arguments of its block.</summary>
    private void ExecuteLogic(CommandSetting setting)
    {
      var values = _blockArguments.GetValueOrDefault(setting.Code) ?? new Dictionary<string, string>(StringComparer.Ordinal);
      _blockArguments.Remove(setting.Code);
      if (_logics.TryGetValue(setting.Code, out CommandLogic logic))
        logic.Run(values, setting.Arguments, new LogicHost(this, setting.Code));
    }

    /// <summary>What the actions of the logic do in the interpreter.</summary>
    private sealed class LogicHost(NCInterpreter interpreter, string code) : ILogicHost
    {
      public void Dwell(double seconds) => interpreter.CLD.AddDelay(seconds);

      public void CallMethod(string name) => interpreter.RunCallableMethod(name, executing: true); // checked when the file was read

      public void Warning(string text) => interpreter.Notify($"{code}: {text}", TNCMessageType.nmtWarning);

      public void Error(string text) => interpreter.Notify($"{code}: {text}", TNCMessageType.nmtError);

      /// <summary>
      /// The coordinate system of the project with this number, as G54 does it; any number, not only 54…59 (a G54.1 P1
      /// of the logic gives its own number). The project must have a coordinate system with this number.
      /// </summary>
      public void Origin(double number)
      {
        interpreter._activeWorkpieceCoordinateSystem = number;
        interpreter.CLD.AddOrigin(number);
      }
    }

    private void ReportConfiguration()
    {
      if (_configurationPath == null)
        return;

      if (_configurationError != null)
      {
        Notify($"Файл настройки команд не прочитан, все команды выполняются стандартно. {_configurationPath}: {_configurationError}", TNCMessageType.nmtError);
        return;
      }

      if (_configuration == null)
      {
        Log($"Configuration file not found: \"{_configurationPath}\". Every command runs as in the base interpreter.", TNCMessageType.nmtInfo);
        return;
      }

      foreach (CommandSetting setting in _configuration.Settings)
      {
        if (setting.Mode == ExecutionMode.CallMethod && FindCallableMethod(setting.Method) == null)
          Notify($"{setting.Code}: действие \"{setting.Method}\" неизвестно, команда выполняется стандартно.", TNCMessageType.nmtWarning);
      }

      foreach (string error in _logicErrors)
        Notify(error, TNCMessageType.nmtError);

      foreach (string error in _aliasErrors)
        Notify(error, TNCMessageType.nmtWarning);

      foreach (string code in _skippedCommands)
        Notify($"{code}: добавлять можно только команды G и M с номером или слова из латинских букв (WZW), команда не читается.", TNCMessageType.nmtWarning);

      Log($"Configuration file: \"{_configurationPath}\", {_configuration.Settings.Count()} command(s) changed" +
          (_addedCommands.Count > 0 ? $", added: {string.Join(" ", _addedCommands)}" : "") +
          (_addedArguments.Count > 0 ? $", added arguments: {string.Join(" ", _addedArguments.Select(a => a.Name[ArgumentRegisterPrefix.Length..]))}" : "") +
          (_aliases.Count > 0 ? $", executed as: {string.Join(" ", _aliases.Values.Select(a => $"{a.Code}={a.Target.Name}({a.TargetValue.ToString(System.Globalization.CultureInfo.InvariantCulture)})"))}" : "") +
          ".", TNCMessageType.nmtInfo);
    }

    /// <summary>Called by the base class before the handler of a register: decides by the configuration.</summary>
    /// <returns><c>true</c> to run the handler of the base interpreter.</returns>
    protected override bool CanExecuteRegisterCommand(INCT_BaseReg register)
    {
      if (register == null)
        return base.CanExecuteRegisterCommand(register);
      if (_configuration == null)
        return FanucCanExecute(register) && base.CanExecuteRegisterCommand(register);

      NoteArgument(register);
      if (SettingOf(register) is not { } setting)
        return FanucCanExecute(register) && base.CanExecuteRegisterCommand(register);

      switch (setting.Mode)
      {
        case ExecutionMode.DoNothing:
          return false;
        case ExecutionMode.Wait when setting.WaitFromArguments:
          // the arguments of the block are read after the command: the dwell is queued after them
          _pendingCommands.Enqueue(setting);
          Commands.Add(ConfiguredBlockCommand);
          return false;
        case ExecutionMode.Alias when _aliases.TryGetValue(setting.Code, out AliasRoute alias):
          // the handler of the other command reads the value of the block: give it the value of that command
          register.SetValue(alias.TargetValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
          if (ReferenceEquals(alias.Target, alias.Command))
            return base.CanExecuteRegisterCommand(register); // the same register (G1 as G0): its handler reads the new value
          alias.Target.CommandHandler(register);
          return false;
        case ExecutionMode.Logic when _logics.ContainsKey(setting.Code):
          // the same: the logic reads the arguments of the block
          _pendingCommands.Enqueue(setting);
          Commands.Add(ConfiguredBlockCommand);
          return false;
        case ExecutionMode.Wait:
          CLD.AddDelay(setting.WaitSeconds);
          return false;
        case ExecutionMode.CallMethod when FindCallableMethod(setting.Method) is { } method:
          RunCallableMethod(method.Name);
          return false;
        default:
          // Standard, CallProgram and an unknown action (reported when the file was read)
          return FanucCanExecute(register) && base.CanExecuteRegisterCommand(register);
      }
    }

    /// <summary>The setting of the command a register has read, or <c>null</c>.</summary>
    private CommandSetting SettingOf(INCT_BaseReg register)
    {
      Register definition = _registers?.ItemByName(register.Name);
      if (definition == null || string.IsNullOrEmpty(definition.Addr))
        return null; // an argument: configured with its command

      return _configuration.Find(CommandCode.OfRegister(definition.Addr, definition.Count > 0, register.Flt));
    }

    private static CallableMethodInfo FindCallableMethod(string name) =>
      CallableMethods.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    /// <summary>Runs an action of <see cref="CallableMethods"/>.</summary>
    /// <param name="name">Name of the action.</param>
    /// <param name="executing">
    /// <c>true</c> when called by a logic: the queue of the block is being executed, a command is run at once instead
    /// of being queued.
    /// </param>
    private void RunCallableMethod(string name, bool executing = false)
    {
      switch (name)
      {
        case "CoolantOn":
          CLD.AddCoolant(true, 0);
          break;
        case "CoolantOff":
          CLD.AddCoolant(false, 0);
          break;
        case "CoolantMist":
          CLD.AddCoolant(true, 2);
          break;
        case "CoolantThroughTool":
          CLD.AddCoolant(true, 3);
          break;
        case "SpindleStop":
          _spindle.Command = TNCSpindleCommand.scOff;
          ControlSpindle(executing);
          break;
        case "SpindleCW":
        case "SpindleCCW":
          // the speed is the S of the block, read by its own register as with M3/M4
          _spindle.Direction = name == "SpindleCW";
          _spindle.Command = TNCSpindleCommand.scOn;
          ControlSpindle(executing);
          break;
        case "SpindleOrient":
          CmdSpindleOrient();
          break;
        case "LengthCompensationOff":
          // as G49: the controller of the interpreter applies it with the next move
          SetToolLengthCompensation(TNCLengthCompensationMode.lcOff, _lengthCompensation.IsRTCPModeActive);
          break;
        case "RadiusCompensationOff":
          SetToolRadiusCompensation(TNCRadiusCompensationMode.rcOff); // as G40
          break;
        case "ProgramStop":
          CmdProgramStop();
          break;
        case "OptionalStop":
          CmdOperationStop();
          break;
        case "ProgramEnd":
          CmdProgramEnd();
          break;
        case "AxesBrakesAuto":
        case "AxesBrakesOff":
          SetAutoAxesBrakes(name == "AxesBrakesAuto");
          break;
        default:
          throw new InvalidOperationException($"The action \"{name}\" is in CallableMethods but has no implementation.");
      }
    }

    /// <summary>
    /// Turns the automatic brakes of the axes of the CAM system on or off: when on, the CAM system clamps an axis that
    /// does not move and unclamps it before it moves.
    /// </summary>
    private void SetAutoAxesBrakes(bool on)
    {
      if (CLD is INCT_CLData_AutoAxesBrakes brakes)
      {
        brakes.AutoAxesBrakes = on;
        return;
      }
      if (!_axesBrakesWarned)
      {
        _axesBrakesWarned = true;
        Notify("Тормоза осей: эта версия ENCY не умеет выводить тормоза осей, команда пропущена.", TNCMessageType.nmtWarning);
      }
    }

    /// <summary>The warning that the CAM system has no automatic brakes was shown.</summary>
    private bool _axesBrakesWarned;

    /// <summary>Outputs the spindle state set by an action.</summary>
    private void ControlSpindle(bool executing)
    {
      if (executing)
        ExecuteSpindleCommand();
      else
        Commands.Add(CommandType.SpindleControl);
    }

    private void Notify(string message, TNCMessageType messageType)
    {
      Log(message, messageType);
      Kernel?.Notify(message, messageType);
    }
  }
}
