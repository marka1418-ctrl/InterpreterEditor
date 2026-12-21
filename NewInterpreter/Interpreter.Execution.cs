namespace STNCInterpreter
{
  public partial class NCInterpreter : AbstractInterpreter
  {
    /// <summary>Number of the last called subprogram.</summary>
    private int _lastCalledSubprogramNumber = -1;
    /// <summary>Object of the last called subprogram.</summary>
    private INCT_Program _lastCalledSubprogram;

    /// <summary>
    /// Executes a command associated with the passed parameter in the context of machine control program interpretation.
    /// </summary>
    /// <remarks>
    /// This method analyzes the pointer to the command parameter and calls the corresponding processing method
    /// depending on the command type.
    /// </remarks>
    /// <param name="execParam">Pointer to the command parameter that determines the type of operation to be performed.</param>
    protected override void ExecuteParameterCommand(IntPtr execParam)
    {
      switch (execParam)
      {
        case CommandType.Move:
          ExecuteMoveCommand();
          break;
        case CommandType.ToolLengthCompensation:
          ExecuteLengthCompensationCommand();
          break;
        case CommandType.ToolRadiusCompensation:
          ExecuteRadiusCompensationCommand();
          break;
        case CommandType.WorkpieceCoordinateSystem:
          ExecuteCoordinateSystemCommand();
          break;
        case CommandType.OriginShift:
          ExecuteNullPointShiftCommand();
          break;
        case CommandType.DrillingCycle:
          ExecuteDrillingCycleCommand();
          break;
        case CommandType.SpindleControl:
          ExecuteSpindleCommand();
          break;
        case CommandType.TiltedPlane:
          ExecuteTiltedPlaneCommand();
          break;
        case CommandType.Subprogram:
          ExecuteSubprogramCallCommand();
          break;
        case CommandType.PolarInterpolation:
          ExecutePolarInterpolationCommand();
          break;
        case CommandType.Dwell:
          ExecuteDwellCommand();
          break;
        case CommandType.LocalCoordinateSystem:
          ExecuteLocalCoordinateSystemCommand();
          break;
        default:
          ExecuteCustomCommand(execParam);
          break;
      }
    }

    /// <summary>
    /// Executes a movement command.
    /// </summary>
    private void ExecuteMoveCommand()
    {
      if (_feedrateType == FeedrateType.Unspecified)
      {
        _feedrateType = FeedrateType.Working;
        CLD.OutFeed(TNCFeedType.ffWorking, _feedrate, _isFeedPerMinute);
      }

      if (_motionType is MotionType.Linear or MotionType.Rapid)
        _linearMotionFormer?.MakeWorkpath();
      else
        _circularMotionFormer?.MakeWorkpath(GetLastPlane());
    }

    /// <summary>
    /// Returns the last active machining plane.
    /// </summary>
    /// <returns>Plane type.</returns>
    private TNCPlaneType GetLastPlane()
    {
      if (_interpolationType == InterpolationType.Polar && _polarPlane is >= TNCPlaneType.ptXY and <= TNCPlaneType.ptZX)
        return _polarPlane;

      return _lastPlane is >= TNCPlaneType.ptXY and <= TNCPlaneType.ptZX ? _lastPlane : TNCPlaneType.ptXY;
    }

    /// <summary>
    /// Performs tool length compensation.
    /// </summary>
    private void ExecuteLengthCompensationCommand() => _lengthCompensation.Compensate(GetLastPlane());

    /// <summary>
    /// Performs tool radius compensation.
    /// </summary>
    private void ExecuteRadiusCompensationCommand() => _radiusCompensation.Compensate();

    /// <summary>
    /// Sets the workpiece coordinate system.
    /// </summary>
    private void ExecuteCoordinateSystemCommand()
    {
      if (_activeWorkpieceCoordinateSystem >= 54 && _activeWorkpieceCoordinateSystem < 60)
        CLD.AddOrigin(_activeWorkpieceCoordinateSystem);
    }

    /// <summary>
    /// Processes the zero point shift command.
    /// </summary>
    private void ExecuteNullPointShiftCommand()
    {
      if (!CheckCurrentPointExists())
        return;

      Point3D currentPoint = GetCurrentPoint();
      for (int i = 1; i <= 3; i++)
      {
        _originShift[i] = _originShiftFlags[i]
          ? currentPoint[i] - _originShift[i]
          : 0;
      }
      CLD.AddOriginByShift(_originShift);

      _originShift = Point3D.Zero;
      _originShiftFlags.Reset();
    }

    /// <summary>
    /// Checks if there were movements along X, Y and Z axes.
    /// </summary>
    private bool CheckCurrentPointExists()
    {
      return CheckXYZIndexes() &&
             CLD.WasAxisMovement(_machineAxes.XAxis) &&
             CLD.WasAxisMovement(_machineAxes.YAxis) &&
             CLD.WasAxisMovement(_machineAxes.ZAxis);
    }

    /// <summary>
    /// Checks if X, Y, Z axis indexes exist.
    /// </summary>
    private bool CheckXYZIndexes() =>
      _machineAxes.XAxis != -1 &&
      _machineAxes.YAxis != -1 &&
      _machineAxes.ZAxis != -1;

    /// <summary>
    /// Gets the current position along X, Y, Z axes.
    /// </summary>
    /// <returns>A <see cref="Point3D"/> object with the current coordinates.</returns>
    private Point3D GetCurrentPoint() => new(
      CLD.GetAxisValue(_machineAxes.XAxis),
      CLD.GetAxisValue(_machineAxes.YAxis),
      CLD.GetAxisValue(_machineAxes.ZAxis));

    /// <summary>
    /// Executes a drilling cycle.
    /// </summary>
    private void ExecuteDrillingCycleCommand() => _drillingCycles.ExecuteCycle(GetLastPlane(), _feedrate, _isFeedPerMinute);

    /// <summary>
    /// Executes a spindle control command.
    /// </summary>
    private void ExecuteSpindleCommand()
    {
      BeforeSpindleCommand();
      _spindle.ExecuteCommand(_spindle.Command);
    }

    /// <summary>
    /// Executes a tilted working plane command.
    /// </summary>
    private void ExecuteTiltedPlaneCommand()
    {
      if (_isTiltedPlaneActive)
      {
        _originShiftRotate.AddOriginByShiftAndRotate(_originShift, _originRotation.X, _originRotation.Y, _originRotation.Z, TNCEulerAnglesConvention.eacZXZ,
                                                true, true,
                                                TNCSPositioningMode.cspmTurn, _originFlipMode);
      }
      else
        CLD.ResetOrigin();

      // Reset tilted working plane parameters
      _originShift = Point3D.Zero;
      _originRotation = Point3D.Zero;
      _originShiftFlags.Reset();
    }

    /// <summary>
    /// Executes a subprogram call.
    /// </summary>
    private void ExecuteSubprogramCallCommand()
    {
      // Check if subprogram number exists and subprogram string is not empty
      if (_subprogramNumber < 0 || string.IsNullOrEmpty(_subprogramString))
        return;

      int subprogramNumber = _subprogramNumber;
      int repetitionCount = 1;

      if (_subprogramRepetitionCount != -1)             // Subprogram repetition count is set
        repetitionCount = _subprogramRepetitionCount;
      else if (_subprogramString.Length > 4)            // Length of string with subprogram number and repetition count > 4
      {
        // Parse the last 4 characters as subprogram number, the rest as repetition count
        if (!int.TryParse(_subprogramString.AsSpan(^4), out subprogramNumber) ||
            !int.TryParse(_subprogramString.AsSpan(0, _subprogramString.Length - 4), out repetitionCount))
          return; // Parsing failed, exit
      }

      // Validate subprogram number, repetition count and try to get the program manager interface
      if (repetitionCount <= 0 || subprogramNumber <= 0 || Kernel?.ProgramManager is not INCT_ProgramManager2 pm2)
        return;

      // If the subprogram number has changed, resolve the subprogram object
      if (_lastCalledSubprogramNumber != subprogramNumber)
      {
        // Prepare registers for subprogram search
        var startReg = _registers.ItemByName("Subprogram");
        var stopReg = _registers.ItemByName("MSubprogramReturns");
        RegisterValues startValues = new();
        startValues.Add(subprogramNumber);

        _lastCalledSubprogramNumber = -1;
        // Try to get the subprogram part by registers
        _lastCalledSubprogram = pm2.GetPartByRegisters(startReg, startValues, stopReg, stopReg.Values, TNCGetPartOrigin.gpoFromCurPos);

        // If not found, exit
        if (_lastCalledSubprogram == null)
          return;

        // Save the number of the last called subprogram
        _lastCalledSubprogramNumber = subprogramNumber;
      }

      // Call the subprogram with the specified repetition count
      Kernel.DoSubprogram(_lastCalledSubprogram, repetitionCount);
    }

    /// <summary>
    /// Executes polar interpolation.
    /// </summary>
    private void ExecutePolarInterpolationCommand() => CLD.OutPolarInterpolation(_interpolationType == InterpolationType.Polar);

    /// <summary>
    /// Executes a dwell time command.
    /// </summary>
    private void ExecuteDwellCommand() => CLD.AddDelay(_dwellTime);

    /// <summary>
    /// Executes a local coordinate system command
    /// </summary>
    private void ExecuteLocalCoordinateSystemCommand()
    {
      // Reset origin and shifts if all origin flags are set and origin is zero
      if (_lcsOriginFlags.X && _lcsOriginFlags.Y && _lcsOriginFlags.Z &&
          _lcsOrigin.Equals(Point3D.Zero))
      {
        CLD.ResetOrigin();
        _lcsShift = Point3D.Zero;
        _lcsCurrentShift = Point3D.Zero;
      }

      // Calculate LCS shift values
      for (int i = 1; i <= 3; i++)
      {
        if (_lcsOriginFlags[i])
          _lcsShift[i] = _lcsOrigin[i] - (_isAbsoluteMode ? _lcsCurrentShift[i] : _lcsShift[i]);
        else
          _lcsShift[i] = 0;
      }

      CLD.AddOriginByShift(_lcsShift);

      // Update current shift and reset flags
      for (int i = 1; i <= 3; i++)
      {
        if (_lcsOriginFlags[i])
          _lcsCurrentShift[i] += _lcsShift[i];

        if (!_isAbsoluteMode)
          _lcsShift[i] = 0;

        _lcsOriginFlags[i] = false;
      }
    }
  }
}