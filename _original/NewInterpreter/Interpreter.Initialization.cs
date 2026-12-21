namespace STNCInterpreter
{
  public partial class NCInterpreter : AbstractInterpreter
  {
    /// <summary>
    /// Writes a message to the log.
    /// </summary>
    /// <param name="message">Message to log.</param>
    /// <param name="messageType">Message type.</param>
    private void Log(string message, TNCMessageType messageType)
    {
      Kernel?.Log(message, messageType);
    }

    /// <summary>
    /// Initializes the interpreter, preparing all controllers and components for operation.
    /// </summary>
    public override void Initialize()
    {
      InitializeAnalyzer();      // Set up control program text analyzer
      InitializeMotion();        // Initialize motion formers
      InitializeControllers();   // Initialize interpreter controllers
      InitializeRegisters();     // Initialize registers
      InitializeSettings();      // Initialize default settings
      InitializeCustom();        // Custom code of this interpreter, see Interpreter.Custom.cs
    }

    /// <summary>
    /// Initializes the machine control program text analyzer.
    /// </summary>
    private void InitializeAnalyzer()
    {
      if (Analyzer == null)
        return;

      Analyzer.BeginUpdate();
      try
      {
        // Configure analyzer parameters
        Analyzer.CanUseEqualToAssignRegister = false;  // Cannot use '=' sign to assign value to register
        Analyzer.LineBeginWithNumber = false;          // Control program line cannot start with a number

        // Add support for various comment styles
        Analyzer.Comments.Add("(", ")");     // Comments in parentheses (comment)
        Analyzer.Comments.Add("(*", "*)");   // Comments in style (*comment*) 
        Analyzer.Comments.Add("!", "");      // Comments starting with exclamation mark !comment
        Analyzer.Comments.Add(";", "");      // Comments starting with semicolon ;comment

        // Add support for square brackets for expressions
        Analyzer.Brackets.Add('[', ']');     // Parameterization and expressions in square brackets [expression]
      }
      finally
      {
        Analyzer.EndUpdate();
      }
    }

    /// <summary>
    /// Initializes the interpreter controllers.
    /// </summary>
    private void InitializeControllers()
    {
      // Initialize controllers with necessary interfaces
      _spindle.Initialize(CLD, _systemState?.SpindleState);
      _lengthCompensation.Initialize(CLD);
      _radiusCompensation.Initialize(CLD);
      _drillingCycles.Initialize(CLD, EQ, _spindle, GetDrillingCyclesAxisIndexes());
    }

    /// <summary>
    /// Gets axis indexes for drilling cycles.
    /// </summary>
    /// <returns>Object with axis indexes for drilling cycles.</returns>
    private TNCDCAxisIndexes GetDrillingCyclesAxisIndexes() => new()
    {
      X = _machineAxes?.XAxis ?? -1,
      Y = _machineAxes?.YAxis ?? -1,
      Z = _machineAxes?.ZAxis ?? -1
    };

    /// <summary>
    /// Initializes tool motion.
    /// </summary>
    private void InitializeMotion()
    {
      InitializeLinearMotion();   // Configure linear motion
      InitializeCircularMotion(); // Configure circular motion
      base.Initialize();          // Call base class initialization
    }

    /// <summary>
    /// Initializes linear motion parameters.
    /// </summary>
    private void InitializeLinearMotion()
    {
      // Create linear motion former
      _linearMotionFormer = CreateLinearMotionFormer();
      _linearMotionFormer.ClearGotoMode = true;  // Enable motion mode reset
      _linearMotionFormer.ClearAxesIndexes();    // Clear axis indexes

      // Initialize machine axis indexes
      _machineAxes = new MachineAxisIndexes(Kernel, EQ, SS);
      _machineAxes.InitializeAxes(_registers);
      _machineAxes.InitializeLinearMotionFormerAxis(_linearMotionFormer);
    }

    /// <summary>
    /// Creates an object for forming linear motion.
    /// </summary>
    /// <returns>Linear motion former interface.</returns>
    /// <exception cref="InvalidOperationException">If failed to get former interface.</exception>
    private INCT_LinearMotionFormer CreateLinearMotionFormer() =>
        CLD?.CreateLinearMotionFormer() as INCT_LinearMotionFormer
        ?? throw new InvalidOperationException("Failed to create INCT_LinearMotionFormer interface");

    /// <summary>
    /// Initializes circular motion parameters.
    /// </summary>
    private void InitializeCircularMotion() => _circularMotionFormer = CreateCircularMotionFormer();

    /// <summary>
    /// Creates an object for forming circular motion.
    /// </summary>
    /// <returns>Circular motion former interface.</returns>
    /// <exception cref="InvalidOperationException">If failed to get former interface.</exception>
    private INCT_CircularMotionFormer CreateCircularMotionFormer() =>
        CLD?.CreateCircularMotionFormer() as INCT_CircularMotionFormer
        ?? throw new InvalidOperationException("Failed to create INCT_CircularMotionFormer interface");

    /// <summary>
    /// Initializes the interpreter registers.
    /// </summary>
    private void InitializeRegisters()
    {
      if (_registers == null)
      {
        Log("INCT_RegisterLists interface is not available.", TNCMessageType.nmtError);
        return; // Abort initialization if registers are not available
      }

      // Get references to main registers for quick access
      _coordinateSystemRegister = _registers.ItemByName("COORDSYS");
      _planeRotationRegister = _registers.ItemByName("GPlaneRot");
      _cycleRegister = _registers.ItemByName("CYCLE");
      _constantSurfaceSpeedControlRegister = _registers.ItemByName("GCSS");
      _subprogramCallRegister = _registers.ItemByName("MSubprogramCall");
      _interpolationRegister = _registers.ItemByName("INTERP");
      _dwellRegister = _registers.ItemByName("DWELL");
      _localCoordinateSystemRegister = _registers.ItemByName(name: "LCS");
    }

    /// <summary>
    /// Initializes default settings for coordinate origin shift and rotation mode from configuration file.
    /// </summary>
    private void InitializeSettings()
    {
      if (_originShiftRotate == null)
      {
        Log("INCT_AddOriginByShiftAndRotate interface not found", TNCMessageType.nmtInfo);
        return;
      }

      // Direct tool position relative to workpiece by default. Can be changed in the INI file.
      _originFlipMode = TNCAddOriginFlipMode.ofmDirect;
      try
      {
        string iniFilePath = Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location)!, "InterpreterSettings.ini");
        if (!File.Exists(iniFilePath))
        {
          Log($"Settings file not found: \"{iniFilePath}\". Using default mode.", TNCMessageType.nmtInfo);
          return;
        }

        ProcessConfigurationFile(iniFilePath);
      }
      catch (Exception ex)
      {
        Log($"Error reading settings file: {ex.Message}. Using default mode.", TNCMessageType.nmtInfo);
      }
    }

    /// <summary>
    /// Process configuration file
    /// </summary>
    private void ProcessConfigurationFile(string iniFilePath)
    {
      Log($"Using settings file: \"{iniFilePath}\"", TNCMessageType.nmtInfo);
      var iniFile = new IniFile(iniFilePath);

      string flipModeSetting = iniFile.ReadString("Main", "AddOriginFlipMode", "");
      Log($"AddOriginFlipMode: \"{flipModeSetting}\"", TNCMessageType.nmtInfo);

      _originFlipMode = flipModeSetting.ToLowerInvariant() switch
      {
        "nearest" => TNCAddOriginFlipMode.ofmNearest,
        "alternate" => TNCAddOriginFlipMode.ofmAlternate,
        _ => _originFlipMode // Keep default value (ofmDirect)
      };

      Log($"Set mode {_originFlipMode} for tool position relative to workpiece", TNCMessageType.nmtInfo);
    }
  }
}