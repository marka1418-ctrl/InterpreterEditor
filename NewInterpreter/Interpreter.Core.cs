namespace STNCInterpreter
{
  /// <summary>
  /// Main class of the machine control program interpreter.
  /// </summary>
  public partial class NCInterpreter : AbstractInterpreter
  {
    #region Fields and dependencies
    //==================================================================================================================
    // Interfaces and motion formers
    //==================================================================================================================
    /// <summary>Extended CNC system state</summary>
    private INCT_SysState2 _systemState;
    /// <summary>Access to the control program text.</summary>
    private readonly INCT_GetPartByUser _programAccessor = null;
    /// <summary>Coordinate system configuration with support for shift and rotation.</summary>
    private INCT_AddOriginByShiftAndRotate _originShiftRotate;
    /// <summary>Linear motion former.</summary>
    private INCT_LinearMotionFormer _linearMotionFormer;
    /// <summary>Circular motion former.</summary>
    private INCT_CircularMotionFormer _circularMotionFormer;

    //==================================================================================================================
    // State flags
    //==================================================================================================================
    /// <summary>Flag indicating feed per minute mode (G96, G97).</summary>
    /// <remarks>Default value - <c>true</c> (mm/min), <c>false</c> (mm/rev).</remarks>
    private bool _isFeedPerMinute = true;
    /// <summary>Flag indicating tilted working plane.</summary>
    private bool _isTiltedPlaneActive;

    //==================================================================================================================
    // Machining parameters
    //==================================================================================================================
    /// <summary>Current tool motion type.</summary>
    private MotionType _motionType;
    /// <summary>Current tool movement speed type.</summary>
    private FeedrateType _feedrateType = FeedrateType.Unspecified;
    /// <summary>Feedrate value (in mm/min or mm/rev).</summary>
    private double _feedrate;
    /// <summary>Dwell time in seconds.</summary>
    private double _dwellTime;
    /// <summary>Last active machining plane.</summary>
    private TNCPlaneType _lastPlane = (TNCPlaneType)(-1);
    /// <summary>Current interpolation type for toolpath processing.</summary>
    private InterpolationType _interpolationType = InterpolationType.Cartesian;
    /// <summary>Active workpiece coordinate system identifier.</summary>
    private double _activeWorkpieceCoordinateSystem;
    /// <summary>Tool position relative to workpiece (direct, nearest, alternate).</summary>
    private TNCAddOriginFlipMode _originFlipMode;
    /// <summary>Workpiece coordinate system shift.</summary>
    private Point3D _originShift = new();
    /// <summary>Workpiece coordinate system rotation.</summary>
    private Point3D _originRotation = new();
    /// <summary>Axis coordinate change flags.</summary>
    private Point3DFlags _originShiftFlags = new();

    /// <summary>Local Coordinate System origin point.</summary>
    private Point3D _lcsOrigin = new();
    /// <summary>Local Coordinate System shift.</summary>
    private Point3D _lcsShift = new();
    /// <summary>Current Local Coordinate System shift point.</summary>
    private Point3D _lcsCurrentShift = new();
    /// <summary>Local Coordinate System origin point flags.</summary>
    private Point3DFlags _lcsOriginFlags = new();

    //==================================================================================================================
    // Machine controllers
    //==================================================================================================================
    /// <summary>Machine axis index controller.</summary>
    private MachineAxisIndexes _machineAxes;
    /// <summary>Machine spindle controller.</summary>
    private Spindle _spindle = new();
    /// <summary>Tool length compensation controller.</summary>
    private ToolLengthCompensation _lengthCompensation = new();
    /// <summary>Tool radius compensation controller.</summary>
    private ToolRadiusCompensation _radiusCompensation = new();
    /// <summary>Drilling cycle controller.</summary>
    private DrillingCycles _drillingCycles = new();

    //==================================================================================================================
    // Subprogram parameters
    //==================================================================================================================
    /// <summary>Subprogram number.</summary>
    private int _subprogramNumber;
    /// <summary>String containing subprogram number and repetition count.</summary>
    private string _subprogramString = string.Empty;
    /// <summary>Subprogram repetition count.</summary>
    private int _subprogramRepetitionCount;

    //==================================================================================================================
    // Registers
    //==================================================================================================================
    /// <summary>Coordinate System register.</summary>
    private Register _coordinateSystemRegister;
    /// <summary>Plane rotation register.</summary>
    private Register _planeRotationRegister;
    /// <summary>Drilling cycle register.</summary>
    private Register _cycleRegister;
    /// <summary>Constant Surface Speed control register.</summary>
    private Register _constantSurfaceSpeedControlRegister;
    /// <summary>Subprogram call register.</summary>
    private Register _subprogramCallRegister;
    /// <summary>Interpolation register.</summary>
    private Register _interpolationRegister;
    /// <summary>Dwell register.</summary>
    private Register _dwellRegister;
    /// <summary>Local Coordinate System register.</summary>
    private Register _localCoordinateSystemRegister;
    /// <summary>Polar interpolation plane.</summary>
    private TNCPlaneType _polarPlane;
    #endregion

    /// <summary>
    /// Sets interfaces for interaction with the CNC system.
    /// </summary>
    /// <param name="interfaceObj">Interface object to set.</param>
    public override void SetInterface(object interfaceObj)
    {
      if (interfaceObj == null)
        return;

      // Call the base implementation to set common interfaces
      base.SetInterface(interfaceObj);

      // Set system state interface if available
      if (interfaceObj is INCT_SysState2 systemState)
        _systemState = systemState;

      // Set coordinate system origin interface if available and not already set
      if (_originShiftRotate == null && interfaceObj is INCT_AddOriginByShiftAndRotate originShiftAndRotate)
        _originShiftRotate = originShiftAndRotate;
    }

    /// <inheritdoc />
    public override void TransLine(string currentLine, out int processedChars, out bool nextLine, out bool breakLine)
    {
      bool handled = false;
      processedChars = 0;
      nextLine = false;
      breakLine = false;
      TransLineCustom(currentLine, ref processedChars, ref handled);
      if (handled)
        return;

      CurrentLine = string.IsNullOrEmpty(CurrentLine) ? currentLine : CurrentLine;
      base.TransLine(currentLine, out processedChars, out nextLine, out breakLine);
    }

    /// <summary>
    /// Determines the register by address.
    /// </summary>
    /// <param name="address">Register address.</param>
    /// <param name="index">Index of found register.</param>
    /// <returns><c>True</c> if register is found; otherwise <c>false</c>.</returns>
    public override bool DefineRegister(string address, out int index)
    {
      index = -1;
      if (string.IsNullOrEmpty(address))
        return false;

      DefineCustomRegister(address.ToUpperInvariant(), ref index);
      if (index >= 0)
        return true;

      Register? FindRegister(string name, Register? conditionReg, ValueValidationProcedureHandler? condition, bool flag)
      {
        if (!flag && conditionReg != null && !Commands.IsActive(conditionReg, condition))
          return null;

        return _registers?.ItemByName(name);
      }

      (bool Success, int Index) TryFindRegister(params (string Name, Register? Reg, ValueValidationProcedureHandler? Condition, bool Flag)[] candidates)
      {
        foreach (var (name, reg, condition, flag) in candidates)
        {
          if (FindRegister(name, reg, condition, flag) is { } foundReg)
            return (true, foundReg.Index);
        }

        return (false, -1);
      }

      var (success, foundIndex) = address.ToUpperInvariant() switch
      {
        "X" => TryFindRegister(("X CS", _coordinateSystemRegister, IsCoordinateSystemRegister, false),
                                           ("X axes CS", _planeRotationRegister, null, false),
                                           ("X CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive()),
                                           ("X DWELL", _dwellRegister, null, false),
                                           ("X LCS", _localCoordinateSystemRegister, IsLocalCoordinateSystemRegister, false)),
        "Y" => TryFindRegister(("Y CS", _coordinateSystemRegister, IsCoordinateSystemRegister, false),
                                           ("Y axes CS", _planeRotationRegister, null, false),
                                           ("Y CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive()),
                                           ("Y LCS", _localCoordinateSystemRegister, IsLocalCoordinateSystemRegister, false)),
        "Z" => TryFindRegister(("Z CS", _coordinateSystemRegister, IsCoordinateSystemRegister, false),
                                           ("Z axes CS", _planeRotationRegister, null, false),
                                           ("Z CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive()),
                                           ("Z LCS", _localCoordinateSystemRegister, IsLocalCoordinateSystemRegister, false)),
        "I" => TryFindRegister(("I CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive()),
                                           ("I Rot CS", _planeRotationRegister, null, false)),
        "J" => TryFindRegister(("J CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive()),
                                           ("J Rot CS", _planeRotationRegister, null, false)),
        "K" => TryFindRegister(("K Rot CS", _planeRotationRegister, null, false),
                                           ("K CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive())),
        "R" => TryFindRegister(("R CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive())),
        "Q" => TryFindRegister(("Q CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive())),
        "P" => TryFindRegister(("P CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive()),
                                           ("P Sub", _subprogramCallRegister, null, false)),
        "F" => TryFindRegister(("F CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive())),
        "S" => TryFindRegister(("SpindleCSS", _constantSurfaceSpeedControlRegister, null, false)),
        "L" => TryFindRegister(("L Sub", _subprogramCallRegister, null, false),
                                           ("L CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive())),
        "E" => TryFindRegister(("E CYCL", _cycleRegister, IsDrillingCycleRegister, IsDrillingCycleActive())),
        _ => (false, -1)
      };

      index = foundIndex;
      return success;
    }

    /// <summary>
    /// Checks if the workpiece coordinate system setup register is active.
    /// </summary>
    /// <param name="value">Value to check.</param>
    /// <returns><c>True</c> if G92 coordinate system is active, otherwise <c>False</c>.</returns>
    private bool IsCoordinateSystemRegister(double value) => value == 92;

    /// <summary>
    /// Checks if the local coordinate system setup register is active.
    /// </summary>
    /// <param name="value">Value to check.</param>
    /// <returns><c>True</c> if G52 coordinate system is active, otherwise <c>False</c>.</returns>
    private bool IsLocalCoordinateSystemRegister(double value) => value == 52;

    /// <summary>
    /// Checks if the drilling cycle register is active.
    /// </summary>
    /// <param name="value">Value to check.</param>
    /// <returns><c>True</c> if drilling cycle is active, otherwise <c>False</c>.</returns>
    private bool IsDrillingCycleRegister(double value) => value is 73 or 74 or 76 or >= 81 and <= 89;


    /// <summary>
    /// Checks if drilling cycle is active.
    /// </summary>
    /// <returns><c>True</c> if drilling cycle is active, otherwise <c>False</c>.</returns>
    private bool IsDrillingCycleActive() => _drillingCycles.IsCycleActive() &&
                                            !Commands.IsActive(_cycleRegister, value => value == 80) &&
                                            !Commands.IsActive(_interpolationRegister, null);

    /// <summary>
    /// Prepares the interpreter before block processing.
    /// </summary>
    public override void BeforeInterprete()
    {
      InitializeBlockInterpolation();
      BeforeInterpreteCustom();         // Custom code of this interpreter, see Interpreter.Custom.cs
    }

    /// <summary>
    /// Process commands in subprogram mode.
    /// </summary>
    private void ProcessSubprogramModeCommands()
    {
      // Check for subprogram presence and terminate execution if necessary
      if (SS.BR_ByName["Subprogram"] == null)
        return;

      INCT_BaseReg endReg = SS.BR_ByName["MSubprogramReturns"];
      if (endReg == null)
        return;

      // Check for program completion
      if (BEA.Find(TNCExecObj.exReg, endReg.Idx, 0, out _) != null && _programAccessor != null)
        _programAccessor?.IsEnd();
    }

    /// <summary>
    /// Initializes interpolation before block processing
    /// </summary>
    private void InitializeBlockInterpolation()
    {
      // Process active drilling cycle
      if (IsDrillingCycleActive())
        AddDrillingCycleCommand();

      // Initialize values before block interpretation
      InitializeMotionFormers();
      InitializeCompensation();
    }

    private void InitializeMotionFormers()
    {
      _linearMotionFormer.InitBlock();
      _circularMotionFormer.InitBlock();
      _circularMotionFormer.InitCenterPoint();
    }

    /// <summary>
    /// Initialize compensation
    /// </summary>
    private void InitializeCompensation()
    {
      _lengthCompensation.InitializeBlock();
      _radiusCompensation.InitializeBlock();
    }

    /// <summary>
    /// Performs block interpretation.
    /// </summary>
    public override void Interprete(int execNum)
    {
      base.Interprete(execNum);
    }

    /// <summary>
    /// Completes block interpretation.
    /// </summary>
    public override void AfterInterprete()
    {
      base.AfterInterprete();
    }

    /// <inheritdoc />
    public override void NextOperation()
    {
      // Location for additional logic to be executed when transitioning to the next operation
      NextOperationCustom();
    }
  }
}