using System.Globalization;

namespace STNCInterpreter
{
  /// <summary>
  /// Commands of the Fanuc milling controls the template does not read:
  /// <list type="bullet">
  /// <item>G28 / G29 — return to the reference point through an intermediate point and back;</item>
  /// <item>G10 L2 / L20 — work offsets written by the program, used by G54…G59 and G54.1 P;</item>
  /// <item>G54.1 P — the additional work coordinate systems;</item>
  /// <item>G68 / G68.1 / G69 — rotation of the coordinate system in the plane and in space;</item>
  /// <item>G15 / G16 — polar coordinates;</item>
  /// <item>G93 — inverse time feed;</item>
  /// <item>G33 — thread cutting with the lead in F;</item>
  /// <item>G7.1 / G107 — cylindrical interpolation, the radius of the cylinder in the address of the rotary axis;</item>
  /// <item>after a block with G53 the tool length compensation is active again, as on the control.</item>
  /// </list>
  /// The kernel selects a coordinate system of the project by its number and shifts or rotates the active one; it cannot
  /// place one at a point given from the machine zero. The offsets of G10 are therefore measured from the coordinate
  /// system <see cref="_workOffsetBase"/> of the project (G54): the simulation matches the machine when G54 of the
  /// project stands at the machine zero.
  /// </summary>
  public partial class NCInterpreter
  {
    // queued commands of this file
    private const nint FanucReferenceCommand = 1010;
    private const nint FanucDataInputCommand = 1011;
    private const nint FanucFrameCommand = 1012;
    private const nint FanucPolarCommand = 1013;
    private const nint FanucInverseTimeFeedCommand = 1014;
    private const nint FanucAdditionalWcsCommand = 1015;
    private const nint FanucRotationCommand = 1016;
    private const nint FanucCylindricalCommand = 1017;

    /// <summary>The key of the external work offset (G10 L2 P0) in <see cref="_workOffsets"/>.</summary>
    private const double ExternalOffsetKey = 0;
    /// <summary>The key of the additional system P in <see cref="_workOffsets"/> is this plus P.</summary>
    private const double AdditionalWcsKey = 1000;

    private static readonly string[] AxisWords = ["X", "Y", "Z", "A", "B", "C"];


    /// <summary>
    /// The registers whose arguments this file reads: register name, tag of the argument names, addresses. By name:
    /// the kernel creates the registers anew when it loads the structure of the interpreter, a reference taken in
    /// <see cref="AddFanucRegisters"/> is not the register of the block.
    /// </summary>
    private readonly List<(string Name, string Tag, string Addresses)> _fanucArgumentOwners = [];
    /// <summary>The arguments read in the block: name of the argument register (<c>X G28</c>) → value.</summary>
    private readonly Dictionary<string, double> _fanucArguments = new(StringComparer.Ordinal);
    /// <summary>Queued commands of this file in the current block, so that each is queued once.</summary>
    private readonly HashSet<nint> _fanucQueued = [];
    /// <summary>Warnings already given: each once per calculation.</summary>
    private readonly HashSet<string> _fanucWarned = new(StringComparer.Ordinal);

    // settings (InterpreterSettings.ini, section [Fanuc])
    /// <summary>Machine coordinates of the reference point by axis.</summary>
    private readonly Dictionary<string, double> _referencePoint = new(StringComparer.Ordinal);
    /// <summary>The coordinate system of the project the offsets of G10 are measured from.</summary>
    private double _workOffsetBase = 54;

    // G28 / G29
    private int _referenceCode;
    /// <summary>The intermediate point of the last G28 in the work coordinates, by axis.</summary>
    private readonly Dictionary<string, double> _referenceIntermediate = new(StringComparer.Ordinal);

    // G10, G54…G59, G54.1
    /// <summary>Work offsets written by G10: key (54…59, <see cref="AdditionalWcsKey"/> + P, 0 external) → offset.</summary>
    private readonly Dictionary<double, Point3D> _workOffsets = [];
    /// <summary>The selected work coordinate system: 54…59, <see cref="AdditionalWcsKey"/> + P; <c>null</c> before the first one.</summary>
    private double? _activeWcsKey;
    /// <summary>The coordinate system was built by <see cref="ApplyFrame"/>: G54…G59 after it are built the same way.</summary>
    private bool _ownFrame;

    // G68 / G68.1
    private sealed record Rotation(Point3D Center, Point3D Axis, double Angle);
    private double _rotationCode;
    private Rotation _rotation;

    // G15 / G16
    private bool _polar;
    private double _polarRadius;
    private double _polarAngle;
    private double _polarCenterFirst;
    private double _polarCenterSecond;
    private double? _polarRadiusWord;
    private double? _polarAngleWord;
    private bool _polarInCycle;

    // G93
    private bool _inverseTime;
    private double _inverseTimeFeed;
    private bool _inverseTimeFeedWritten;
    private readonly Dictionary<string, double> _blockAxisWords = new(StringComparer.Ordinal);

    // G7.1 / G107
    /// <summary>Cylindrical interpolation is on.</summary>
    private bool _cylindrical;

    // G33
    private bool _threading;
    private double _threadLead;

    // G53
    /// <summary>The last code of tool length compensation (43, 43.4, 44, 49): restored after a block with G53.</summary>
    private double _lengthCompensationCode = 49;
    private bool _restoreLengthCompensation;

    /// <summary>Registers of the commands of this file; called first in <see cref="AddCustomRegisters"/>.</summary>
    private void AddFanucRegisters()
    {
      _fanucArgumentOwners.Clear();
      AddFanucCommand("FanucReference", "Reference point return (G28) and return from it (G29)", [28, 29],
        register => { _referenceCode = register.Int; QueueFanuc(FanucReferenceCommand); }, "G28", "XYZABC");
      AddFanucCommand("FanucDataInput", "Programmable data input (G10, G11)", [10, 11],
        register => { if (register.Int == 10) QueueFanuc(FanucDataInputCommand); }, "G10", "LPRXYZ");
      AddFanucCommand("FanucAdditionalWCS", "Additional workpiece coordinate systems (G54.1 P)", [54.1],
        _ => QueueFanucBeforeMotion(FanucAdditionalWcsCommand), "G54.1", "P");
      AddFanucCommand("FanucRotation", "Coordinate system rotation (G68, G68.1)", [68, 68.1],
        register => { _rotationCode = register.Flt; QueueFanucBeforeMotion(FanucRotationCommand); }, "G68", "XYZIJKR");
      AddFanucCommand("FanucPolarCoordinates", "Polar coordinates (G15, G16)", [15, 16], CmdPolarCoordinates, null, null);
      AddFanucCommand("FanucInverseTime", "Inverse time feed (G93)", [93], _ => _inverseTime = true, null, null);
      AddFanucCommand("FanucThread", "Thread cutting (G33)", [33], _ => CmdThreadCutting(), null, null);
      AddFanucCommand("FanucCylindrical", "Cylindrical interpolation (G7.1, G107)", [7.1, 107],
        _ => QueueFanucBeforeMotion(FanucCylindricalCommand), "G7.1", "ABC");
    }

    /// <summary>A G command register of this file and the registers of its arguments (<c>X G28</c>).</summary>
    private void AddFanucCommand(string name, string comment, double[] values, RegisterCommandHandler handler,
                                     string tag, string addresses)
    {
      _registers.AddRegister("G", "", name, comment,
        TNCSign.sgnNoSign, TNCPoint.pntPoint, 2, 1, false, false,
        TNCValueAvailType.vatValue, values, false, handler);
      if (tag == null)
        return;

      foreach (char address in addresses)
      {
        bool integer = address is 'L' or 'P';
        _registers.AddRegister("", "", $"{address} {tag}", $"{tag} {address}",
          TNCSign.sgnMinus, integer ? TNCPoint.pntNoPoint : TNCPoint.pntAlwaysPoint, 5, integer ? 0 : 3, false, false,
          TNCValueAvailType.vatValue, null, false, NoteFanucArgument);
      }
      _fanucArgumentOwners.Add((name, tag, addresses));
    }

    private void NoteFanucArgument(INCT_BaseReg register) => _fanucArguments[register.Name] = register.Flt;

    private double? FanucArgument(string tag, string address) =>
      _fanucArguments.TryGetValue($"{address} {tag}", out double value) ? value : null;

    /// <summary>An address of an argument of a command of this file, while the command is in the block.</summary>
    private void DefineFanucRegister(string address, ref int index)
    {
      if (address.Length != 1)
        return;
      foreach (var (name, tag, addresses) in _fanucArgumentOwners)
      {
        if (addresses.Contains(address[0]) && _registers.ItemByName(name) is { } register && Commands.IsActive(register, null))
        {
          index = _registers.ItemByName($"{address} {tag}")?.Index ?? -1;
          return;
        }
      }
    }

    /// <summary>Reads the settings of this file; called in <see cref="InitializeCustom"/>.</summary>
    private void ReadFanucSettings()
    {
      string location = typeof(NCInterpreter).Assembly.Location;
      string path = string.IsNullOrEmpty(location) ? null : Path.Combine(Path.GetDirectoryName(location)!, "InterpreterSettings.ini");
      if (path == null || !File.Exists(path))
        return;

      try
      {
        var ini = new IniFile(path);
        foreach (string axis in AxisWords)
        {
          if (TryNumber(ini.ReadString("Fanuc", $"ReferencePoint{axis}", ""), out double value))
            _referencePoint[axis] = value;
        }
        if (TryNumber(ini.ReadString("Fanuc", "WorkOffsetBase", ""), out double offsetBase) && offsetBase > 0)
          _workOffsetBase = offsetBase;
        Log($"Fanuc: reference point {string.Join(" ", _referencePoint.Select(p => $"{p.Key}{Text(p.Value)}"))}, " +
            $"G10 offsets from G{Text(_workOffsetBase)} of the project.", TNCMessageType.nmtInfo);
      }
      catch (Exception ex)
      {
        Log($"Fanuc: settings not read: {ex.Message}", TNCMessageType.nmtInfo);
      }
    }

    private static bool TryNumber(string text, out double value) =>
      double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string Text(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Called at the start of every block.</summary>
    partial void BeforeInterpreteCustom()
    {
      _fanucArguments.Clear();
      _fanucQueued.Clear();
      _blockAxisWords.Clear();
      _polarRadiusWord = null;
      _polarAngleWord = null;
      _inverseTimeFeedWritten = false;

      if (_restoreLengthCompensation)
      {
        // G53 cancels the tool length compensation for its block only
        _restoreLengthCompensation = false;
        if (_lengthCompensationCode is 43 or 43.4 or 44)
        {
          _lengthCompensation.SetCompensationMode(
            _lengthCompensationCode == 44 ? TNCLengthCompensationMode.lcOnNegative : TNCLengthCompensationMode.lcOn,
            _lengthCompensationCode == 43.4);
          Commands.Add(CommandType.ToolLengthCompensation);
        }
      }
    }

    /// <summary>
    /// Called before the handler of a register that has no setting of the user: notes what the commands of this file
    /// need and takes the words they change.
    /// </summary>
    /// <returns><c>true</c> to run the handler of the template.</returns>
    private bool FanucCanExecute(INCT_BaseReg register)
    {
      string name = register.Name;
      switch (name)
      {
        case "WorkpieceCS":
          _activeWcsKey = register.Flt;
          if (!NeedsOwnFrame(register.Flt))
            return true;
          _activeWorkpieceCoordinateSystem = register.Flt;
          QueueFanucBeforeMotion(FanucFrameCommand);
          return false;

        case "GPlaneRot" when register.Flt == 69 && _rotation != null:
          _rotation = null;
          QueueFanucBeforeMotion(FanucFrameCommand);
          return true;

        case "INTERP":
          if (_threading)
          {
            _threading = false;
            _feedrateType = FeedrateType.Unspecified; // the next move gives its feed again
          }
          return true;

        case "FeedrateType":
          if (_inverseTime)
          {
            _inverseTime = false;
            _feedrateType = FeedrateType.Unspecified;
          }
          return true;

        case "KORDL":
          _lengthCompensationCode = register.Flt;
          return true;

        case "COORDSYS" when register.Int == 53:
          _restoreLengthCompensation = true;
          return true;

        case "FEED" when _threading:
          _threadLead = register.Flt;
          OutThreadFeed();
          return false;

        case "FEED" when _inverseTime:
          _inverseTimeFeed = register.Flt;
          _inverseTimeFeedWritten = true;
          return false;
      }

      if (_polar && PolarWord(name) is { } polar)
      {
        if (polar.IsRadius)
          _polarRadiusWord = register.Flt;
        else
          _polarAngleWord = register.Flt;
        _polarInCycle = polar.InCycle;
        QueueFanucBeforeMotion(FanucPolarCommand);
        return false;
      }

      if (_inverseTime && Array.IndexOf(AxisWords, name) >= 0)
      {
        _blockAxisWords[name] = register.Flt;
        if (_motionType != MotionType.Rapid)
          QueueFanucBeforeMotion(FanucInverseTimeFeedCommand);
      }
      return true;
    }

    /// <summary>Executes a queued command of this file; <c>false</c> for another command.</summary>
    private bool ExecuteFanucCommand(nint command)
    {
      switch (command)
      {
        case FanucReferenceCommand:
          if (_referenceCode == 28)
            ExecuteReferenceReturn();
          else
            ExecuteReturnFromReference();
          return true;
        case FanucDataInputCommand:
          ExecuteDataInput();
          return true;
        case FanucAdditionalWcsCommand:
          ExecuteAdditionalWcs();
          return true;
        case FanucRotationCommand:
          ExecuteRotation();
          return true;
        case FanucFrameCommand:
          ApplyFrame();
          return true;
        case FanucPolarCommand:
          ExecutePolarCoordinates();
          return true;
        case FanucInverseTimeFeedCommand:
          ExecuteInverseTimeFeed();
          return true;
        case FanucCylindricalCommand:
          ExecuteCylindricalInterpolation();
          return true;
        default:
          return false;
      }
    }

    private void QueueFanuc(nint command)
    {
      if (_fanucQueued.Add(command))
        Commands.Add(command);
    }

    /// <summary>Queues a command before the move or the cycle of the block, which it prepares.</summary>
    private void QueueFanucBeforeMotion(nint command)
    {
      if (!_fanucQueued.Add(command))
        return;
      if (Commands.IsActive(CommandType.DrillingCycle))
        Commands.InsertBefore(CommandType.DrillingCycle, command);
      else if (Commands.IsActive(CommandType.Move))
        Commands.InsertBefore(CommandType.Move, command);
      else
        Commands.Add(command);
    }

    private void WarnOnce(string key, string text)
    {
      if (_fanucWarned.Add(key))
        Notify(text, TNCMessageType.nmtWarning);
    }

    #region G28 / G29

    /// <summary>
    /// G28: rapid to the intermediate point (in G91 from the current position), then rapid to the reference point
    /// in the machine coordinates, on the axes written in the block.
    /// </summary>
    private void ExecuteReferenceReturn()
    {
      var axes = ReferenceAxes();
      if (axes.Count == 0)
      {
        // G28 W0 and the like: the block is not executed, the program goes on (another reading is set up in the editor)
        WarnOnce("G28 axes", "G28 без осей X Y Z A B C (например, G28 W0.): возврат не выполнен, программа продолжается.");
        return;
      }

      OutRapid();
      _linearMotionFormer.InitBlock();
      bool moves = false;
      foreach (var (axis, index, value) in axes)
      {
        double target = _isAbsoluteMode ? value : CLD.GetAxisValue(index) + value;
        _referenceIntermediate[axis] = target;
        if (!_isAbsoluteMode && value == 0)
          continue; // G91 G28 Z0: the intermediate point is where the tool is
        _linearMotionFormer.SetAxisValue(true, index, target);
        moves = true;
      }
      if (moves)
        _linearMotionFormer.MakeWorkpath();

      _linearMotionFormer.InitBlock();
      _linearMotionFormer.SetGotoMode(TNCGotoMode.gtmPhysic); // cleared by the former after the move
      foreach (var (axis, index, _) in axes)
        _linearMotionFormer.SetAxisValue(true, index, _referencePoint.GetValueOrDefault(axis));
      _linearMotionFormer.MakeWorkpath();
      AfterRapid();
    }

    /// <summary>G29: rapid to the intermediate point of the last G28, then to the point written (in G91 from the intermediate point).</summary>
    private void ExecuteReturnFromReference()
    {
      var axes = ReferenceAxes();
      if (axes.Count == 0)
        return;

      OutRapid();
      _linearMotionFormer.InitBlock();
      bool moves = false;
      foreach (var (axis, index, _) in axes)
      {
        if (_referenceIntermediate.TryGetValue(axis, out double intermediate))
        {
          _linearMotionFormer.SetAxisValue(true, index, intermediate);
          moves = true;
        }
        else
          WarnOnce("G29 " + axis, $"G29 {axis}: перед ним не было G28 по {axis} — ход через промежуточную точку пропущен.");
      }
      if (moves)
        _linearMotionFormer.MakeWorkpath();

      _linearMotionFormer.InitBlock();
      foreach (var (axis, index, value) in axes)
      {
        double from = _referenceIntermediate.TryGetValue(axis, out double intermediate) ? intermediate : CLD.GetAxisValue(index);
        _linearMotionFormer.SetAxisValue(true, index, _isAbsoluteMode ? value : from + value);
      }
      _linearMotionFormer.MakeWorkpath();
      AfterRapid();
    }

    private List<(string Axis, int Index, double Value)> ReferenceAxes()
    {
      var axes = new List<(string, int, double)>();
      foreach (string axis in AxisWords)
      {
        if (FanucArgument("G28", axis) is { } value && _machineAxes.IsCorrectAxis(axis, out int index))
          axes.Add((axis, index, value));
      }
      return axes;
    }

    private void OutRapid()
    {
      if (_feedrateType != FeedrateType.Rapid)
        CLD.OutStandardFeed(TNCFeedType.ffRapid);
      _feedrateType = FeedrateType.Rapid;
    }

    /// <summary>G28 and G29 do not change the motion of the program: a G1 after them gives its feed again.</summary>
    private void AfterRapid() =>
      _feedrateType = _motionType == MotionType.Rapid ? FeedrateType.Rapid : FeedrateType.Unspecified;

    #endregion

    #region G10, G54…G59, G54.1, G68, G69

    /// <summary>G10 L2 P0…P6 (G54…G59, P0 external), L20 P1…P300 (G54.1 P): the work offset; G91 adds to it.</summary>
    private void ExecuteDataInput()
    {
      int? l = FanucArgument("G10", "L") is { } lValue ? (int)Math.Round(lValue) : null;
      int? p = FanucArgument("G10", "P") is { } pValue ? (int)Math.Round(pValue) : null;
      double key;
      string name;
      switch (l)
      {
        case 2 when p is >= 0 and <= 6:
          key = p == 0 ? ExternalOffsetKey : 53 + p.Value;
          name = p == 0 ? "внешнее смещение" : $"G{53 + p.Value}";
          break;
        case 20 when p is >= 1 and <= 300:
          key = AdditionalWcsKey + p.Value;
          name = $"G54.1 P{p.Value}";
          break;
        case 1 or 10 or 11 or 12 or 13:
          WarnOnce("G10 tool", $"G10 L{l}: коррекции инструмента из программы не моделируются — берутся из проекта.");
          return;
        case null:
          WarnOnce("G10 L", "G10 без L: что записывать, неизвестно, кадр пропущен.");
          return;
        default:
          WarnOnce($"G10 L{l} P{p}", $"G10 L{l} P{p}: такие данные не моделируются (смещения — L2 P0…P6 и L20 P1…P300), кадр пропущен.");
          return;
      }

      Point3D offset = _workOffsets.GetValueOrDefault(key);
      for (int i = 1; i <= 3; i++)
      {
        if (FanucArgument("G10", "XYZ"[i - 1].ToString()) is { } value)
          offset[i] = _isAbsoluteMode ? value : offset[i] + value;
      }
      _workOffsets[key] = offset;
      Log($"Fanuc: G10 {name} = {offset} from G{Text(_workOffsetBase)} of the project.", TNCMessageType.nmtInfo);

      // the active system changes at once
      if (_activeWcsKey is { } active && (active == key || key == ExternalOffsetKey))
        ApplyFrame();
    }

    /// <summary>G54.1 P: the additional work coordinate system P (P1 without P, as on the control).</summary>
    private void ExecuteAdditionalWcs()
    {
      int p = FanucArgument("G54.1", "P") is { } value ? (int)Math.Round(value) : 1;
      if (p is < 1 or > 300)
      {
        WarnOnce($"G54.1 P{p}", $"G54.1 P{p}: номер дополнительной системы координат — 1…300, кадр пропущен.");
        return;
      }
      _activeWcsKey = AdditionalWcsKey + p;
      ApplyFrame();
    }

    /// <summary>Whether G54…G59 needs the frame of this file: an offset of G10 or a rotation is active.</summary>
    private bool NeedsOwnFrame(double wcs) =>
      _ownFrame || _workOffsets.ContainsKey(wcs) || _workOffsets.ContainsKey(ExternalOffsetKey) || _rotation != null;

    /// <summary>
    /// Builds the coordinate system again: the system of the project, the offset of G10 (and the external one), the
    /// local system of G52, the rotation of G68. Everything is reset first, so nothing is applied twice.
    /// </summary>
    private void ApplyFrame()
    {
      _ownFrame = true;
      CLD.ResetOrigin();
      Point3D shift = _workOffsets.GetValueOrDefault(ExternalOffsetKey);
      double number = 0;
      if (_activeWcsKey is { } key)
      {
        if (_workOffsets.TryGetValue(key, out Point3D offset))
        {
          number = _workOffsetBase;
          shift += offset;
        }
        else if (key > AdditionalWcsKey)
        {
          number = _workOffsetBase;
          int p = (int)(key - AdditionalWcsKey);
          WarnOnce($"G54.1 P{p} offset", $"G54.1 P{p}: смещение не задано командой G10 L20 P{p} — взята G{Text(_workOffsetBase)} проекта без смещения.");
        }
        else
          number = key;
      }

      if (number > 0)
      {
        CLD.AddOrigin(number);
        _activeWorkpieceCoordinateSystem = number;
      }
      if (shift != Point3D.Zero)
        CLD.AddOriginByShift(shift);
      if (_lcsCurrentShift != Point3D.Zero)
        CLD.AddOriginByShift(_lcsCurrentShift);
      if (_rotation != null)
        AddRotation(_rotation);
    }

    /// <summary>
    /// G68 X Y R: rotation by R about the axis of the plane through the point X Y; G68 with I J K and G68.1: rotation
    /// by R about the vector I J K through the point X Y Z. An omitted center coordinate is the current position.
    /// </summary>
    private void ExecuteRotation()
    {
      double? i = FanucArgument("G68", "I"), j = FanucArgument("G68", "J"), k = FanucArgument("G68", "K");
      Point3D axis;
      if (i != null || j != null || k != null || _rotationCode == 68.1)
        axis = new Point3D(i ?? 0, j ?? 0, k ?? 0);
      else
        axis = GetLastPlane() switch
        {
          TNCPlaneType.ptZX => new Point3D(0, 1, 0),
          TNCPlaneType.ptYZ => new Point3D(1, 0, 0),
          _ => new Point3D(0, 0, 1),
        };

      double length = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y + axis.Z * axis.Z);
      if (length < 1e-9)
      {
        WarnOnce("G68 axis", $"G{Text(_rotationCode)}: ось поворота I J K нулевая — поворот не выполнен.");
        return;
      }
      if (FanucArgument("G68", "R") is not { } angle)
      {
        WarnOnce("G68 R", $"G{Text(_rotationCode)} без R: угол поворота 0.");
        angle = 0;
      }

      Point3D current = CurrentPointOrZero();
      var center = new Point3D(FanucArgument("G68", "X") ?? current.X, FanucArgument("G68", "Y") ?? current.Y,
                               FanucArgument("G68", "Z") ?? current.Z);
      _rotation = new Rotation(center, axis * (1 / length), angle);
      ApplyFrame();
    }

    /// <summary>
    /// The rotation as a new origin and Euler angles ZXZ on top of the active system: a point q of the program is at
    /// c + R (q − c), so the origin is c − R c. The rotary axes do not move: the coordinate system turns, not the table.
    /// </summary>
    private void AddRotation(Rotation rotation)
    {
      double[,] r = RotationMatrix(rotation.Axis, rotation.Angle * Math.PI / 180);
      Point3D c = rotation.Center;
      var shift = new Point3D(
        c.X - (r[0, 0] * c.X + r[0, 1] * c.Y + r[0, 2] * c.Z),
        c.Y - (r[1, 0] * c.X + r[1, 1] * c.Y + r[1, 2] * c.Z),
        c.Z - (r[2, 0] * c.X + r[2, 1] * c.Y + r[2, 2] * c.Z));
      var (a, b, g) = EulerZxz(r);
      if (_originShiftRotate != null)
        _originShiftRotate.AddOriginByShiftAndRotate(shift, a, b, g, TNCEulerAnglesConvention.eacZXZ, true, true,
          TNCSPositioningMode.cspmStay, _originFlipMode);
      else
        CLD.AddOriginByShiftAndRotate(shift, a, b, g, TNCEulerAnglesConvention.eacZXZ, true, true);
    }

    /// <summary>The matrix of a rotation by an angle (radians) about a unit axis (Rodrigues).</summary>
    internal static double[,] RotationMatrix(Point3D u, double angle)
    {
      double c = Math.Cos(angle), s = Math.Sin(angle), t = 1 - c;
      return new[,]
      {
        { t * u.X * u.X + c, t * u.X * u.Y - s * u.Z, t * u.X * u.Z + s * u.Y },
        { t * u.X * u.Y + s * u.Z, t * u.Y * u.Y + c, t * u.Y * u.Z - s * u.X },
        { t * u.X * u.Z - s * u.Y, t * u.Y * u.Z + s * u.X, t * u.Z * u.Z + c },
      };
    }

    /// <summary>Intrinsic Euler angles ZXZ (degrees) of a rotation matrix: R = Rz(a) Rx(b) Rz(g).</summary>
    internal static (double A, double B, double G) EulerZxz(double[,] r)
    {
      double b = Math.Acos(Math.Clamp(r[2, 2], -1, 1));
      double a, g;
      if (Math.Abs(Math.Sin(b)) > 1e-9)
      {
        a = Math.Atan2(r[0, 2], -r[1, 2]);
        g = Math.Atan2(r[2, 0], r[2, 1]);
      }
      else
      {
        a = Math.Atan2(r[1, 0], r[0, 0]);
        g = 0;
      }
      const double degrees = 180 / Math.PI;
      return (a * degrees, b * degrees, g * degrees);
    }

    private Point3D CurrentPointOrZero() => CheckCurrentPointExists() ? GetCurrentPoint() : Point3D.Zero;

    #endregion

    #region G7.1 / G107

    /// <summary>
    /// <c>G7.1 C50.</c> turns the cylindrical interpolation on for a cylinder of radius 50 around the rotary axis named in
    /// the block (A, B or C); <c>G7.1 C0</c> turns it off. The kernel develops the moves on the cylinder.
    /// </summary>
    private void ExecuteCylindricalInterpolation()
    {
      string axis = null;
      double radius = 0;
      foreach (string address in AxisWords.Skip(3))
      {
        if (FanucArgument("G7.1", address) is not { } value)
          continue;
        if (axis != null)
        {
          WarnOnce("G7.1 axes", $"G7.1: в кадре две оси поворота ({axis} и {address}); радиус цилиндра взят по {axis}.");
          break;
        }
        axis = address;
        radius = value;
      }

      if (axis == null)
      {
        WarnOnce("G7.1 radius", "G7.1 без оси поворота и радиуса (например, G7.1 C50.): цилиндрическая интерполяция не изменена.");
        return;
      }

      if (radius < 0)
        WarnOnce("G7.1 negative", $"G7.1 {axis}{Text(radius)}: радиус цилиндра отрицательный, взят по модулю.");
      _cylindrical = radius != 0;
      CLD.OutCylindricalInterpolation(_cylindrical, Math.Abs(radius));
      Log(_cylindrical
          ? $"Fanuc: cylindrical interpolation on, rotary axis {axis}, radius {Text(Math.Abs(radius))}."
          : "Fanuc: cylindrical interpolation off.", TNCMessageType.nmtInfo);
    }

    #endregion

    #region G15 / G16

    private void CmdPolarCoordinates(INCT_BaseReg register)
    {
      if (register.Int == 15)
      {
        _polar = false;
        return;
      }

      // the radius and the angle of the current position, from the origin of the workpiece system
      _polar = true;
      Point3D current = CurrentPointOrZero();
      var (first, second) = PlaneAxes();
      _polarCenterFirst = 0;
      _polarCenterSecond = 0;
      _polarRadius = Math.Sqrt(current[first] * current[first] + current[second] * current[second]);
      _polarAngle = Math.Atan2(current[second], current[first]) * 180 / Math.PI;
    }

    /// <summary>The first and the second axis of the plane (1 X, 2 Y, 3 Z): G17 X Y, G18 Z X, G19 Y Z.</summary>
    private (int First, int Second) PlaneAxes() => GetLastPlane() switch
    {
      TNCPlaneType.ptZX => (3, 1),
      TNCPlaneType.ptYZ => (2, 3),
      _ => (1, 2),
    };

    /// <summary>Whether a word is the radius (the first axis of the plane) or the angle (the second) in G16.</summary>
    private (bool IsRadius, bool InCycle)? PolarWord(string registerName)
    {
      bool inCycle = registerName.EndsWith(" CYCL", StringComparison.Ordinal);
      string axis = inCycle ? registerName[..^5] : registerName;
      int index = axis switch { "X" => 1, "Y" => 2, "Z" => 3, _ => 0 };
      if (index == 0)
        return null;
      var (first, second) = PlaneAxes();
      return index == first ? (true, inCycle) : index == second ? (false, inCycle) : null;
    }

    /// <summary>
    /// G16: the radius and the angle of the block as the coordinates of the plane. A radius in G90 is measured from
    /// the origin of the workpiece system, in G91 from the current position; an angle in G91 is added to the last one.
    /// </summary>
    private void ExecutePolarCoordinates()
    {
      var (first, second) = PlaneAxes();
      Point3D current = CurrentPointOrZero();
      if (_polarRadiusWord is { } radius)
      {
        _polarRadius = radius;
        _polarCenterFirst = _isAbsoluteMode ? 0 : current[first];
        _polarCenterSecond = _isAbsoluteMode ? 0 : current[second];
      }
      if (_polarAngleWord is { } angle)
        _polarAngle = _isAbsoluteMode ? angle : _polarAngle + angle;

      double radians = _polarAngle * Math.PI / 180;
      double firstValue = _polarCenterFirst + _polarRadius * Math.Cos(radians);
      double secondValue = _polarCenterSecond + _polarRadius * Math.Sin(radians);
      if (!_isAbsoluteMode)
      {
        firstValue -= current[first];
        secondValue -= current[second];
      }

      string suffix = _polarInCycle ? " CYCL" : "";
      foreach (var (index, value) in new[] { (first, firstValue), (second, secondValue) })
      {
        var word = new FanucWord("XYZ"[index - 1] + suffix, value);
        if (_polarInCycle)
          CmdCycleParameter(word);
        else
          CmdAxisMove(word);
      }
    }

    #endregion

    #region G93, G33

    /// <summary>G93: F is 1 / time of the move in minutes; the feed is the length of the move times F.</summary>
    private void ExecuteInverseTimeFeed()
    {
      if (!_inverseTimeFeedWritten)
        WarnOnce("G93 F", "G93: F надо писать в каждом кадре с рабочим ходом — взято последнее F.");
      if (_inverseTimeFeed <= 0)
        return;

      double linear = 0, rotary = 0;
      foreach (var (axis, value) in _blockAxisWords)
      {
        if (!_machineAxes.IsCorrectAxis(axis, out int index))
          continue;
        double delta = _isAbsoluteMode ? value - CLD.GetAxisValue(index) : value;
        if (axis is "X" or "Y" or "Z")
          linear += delta * delta;
        else
          rotary += delta * delta;
      }
      if (_motionType is MotionType.CircularClockwise or MotionType.CircularCounterClockwise)
        WarnOnce("G93 arc", "G93 с дугой: длина хода взята по хорде, подача дуги приблизительная.");

      double length = linear > 1e-12 ? Math.Sqrt(linear) : Math.Sqrt(rotary); // a move of the rotary axes only: degrees
      if (length <= 1e-9)
        return;
      CLD.OutFeed(TNCFeedType.ffWorking, length * _inverseTimeFeed, true);
      _feedrateType = FeedrateType.Working;
    }

    /// <summary>G33: a linear move with the feed per revolution equal to the lead F.</summary>
    private void CmdThreadCutting()
    {
      _threading = true;
      SetMotionType(1);
      _drillingCycles.CancelCycle();
      Commands.Add(CommandType.Move);
      OutThreadFeed();
    }

    private void OutThreadFeed()
    {
      if (_threadLead <= 0)
        return;
      CLD.OutFeed(TNCFeedType.ffWorking, _threadLead, false);
      _feedrateType = FeedrateType.Working;
    }

    #endregion

    /// <summary>A word computed by this file, given to a handler of the template as if read from the block.</summary>
    private sealed class FanucWord(string name, double value) : INCT_BaseReg
    {
      public void SetValue(string text) => value = double.Parse(text, CultureInfo.InvariantCulture);
      public string Addr => name[..1];
      public string Name => name;
      public string Id => name[..1];
      public int Idx => -1;
      public string Str => value.ToString("R", CultureInfo.InvariantCulture);
      public int Int => (int)Math.Round(value);
      public double Flt => value;
    }
  }
}
