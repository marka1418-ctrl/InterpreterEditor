namespace STNCInterpreter
{
  public partial class NCInterpreter : AbstractInterpreter
  {
    /// <summary>Flag indicating absolute dimension mode (G90, G91).</summary>
    /// <remarks>Default value is <c>true</c> (absolute mode), <c>false</c> (incremental mode).</remarks>
    private bool _isAbsoluteMode = true;

    #region Methods for processing non-modal commands (G-code group 0)
    /// <summary>
    /// Processes dwell command (G04).
    /// </summary>
    private void CmdDwell() => Commands.Add(CommandType.Dwell);

    /// <summary>
    /// Processes dwell time setting (X) for G04 command.
    /// </summary>
    private void CmdSetDwell(INCT_BaseReg register)
    {
      _dwellTime = Math.Clamp(register.Flt, 0.001, 2000.0);
    }

    /// <summary>
    /// Processes Local Coordinate System command (G52).
    /// </summary>
    private void CmdLocalCoordinateSystem() => Commands.Add(CommandType.LocalCoordinateSystem);

    /// <summary>
    /// Processes Local Coordinate System origin setting (X, Y, Z).
    /// </summary>
    public void CmdSetLocalCoordinateSystemOrigin(INCT_BaseReg register)
    {
      int idx = register.Name.ToUpperInvariant() switch
      {
        "X LCS" => 1,
        "Y LCS" => 2,
        "Z LCS" => 3,
        _ => -1
      };

      if (idx == -1)
        return;

      _lcsOrigin[idx] = register.Flt;
      _lcsOriginFlags[idx] = true;
    }

    /// <summary>
    /// Processes coordinate system selection (G53, G92).
    /// </summary>
    private void CmdCoordinateSystem(INCT_BaseReg register)
    {
      switch (register.Int)
      {
        case 53:
          // Set MCS mode [Machine Coordinate System]
          SetToolLengthCompensation(TNCLengthCompensationMode.lcOff, _lengthCompensation.IsRTCPModeActive);
          SetToolRadiusCompensation(TNCRadiusCompensationMode.rcOff);
          _linearMotionFormer.SetGotoMode(TNCGotoMode.gtmPhysic);

          break;
        case 92:
          // Set WCS mode [Workpiece Coordinate System]
          Commands.Add(CommandType.OriginShift);
          break;
      }
    }

    /// <summary>
    /// Processes coordinate shift (X, Y, Z).
    /// </summary>
    private void CmdCoordinateShift(INCT_BaseReg register)
    {
      int index = register.Name switch
      {
        "X CS" => (int)TNCAxisType.axX,
        "Y CS" => (int)TNCAxisType.axY,
        "Z CS" => (int)TNCAxisType.axZ,
        _ => -1
      };

      if (index is < 1 or > 3)
        return;

      _originShift[index] = register.Flt;
      _originShiftFlags[index] = true;
    }
    #endregion

    #region Methods for processing motion commands (G-code group 1)
    /// <summary>
    /// Processes feedrate (F).
    /// </summary>
    private void CmdFeedrate(INCT_BaseReg register)
    {
      _feedrate = register.Flt;
      if (_feedrateType != FeedrateType.Rapid)
      {
        _feedrateType = FeedrateType.Working;
        CLD.OutFeed(TNCFeedType.ffWorking, _feedrate, _isFeedPerMinute);
      }
    }

    /// <summary>
    /// Processes interpolation command (G00, G01, G02, G03).
    /// </summary>
    /// <param name="register">Register with interpolation parameters.</param>
    private void CmdInterpolation(INCT_BaseReg register)
    {
      switch (register.Int)
      {
        case 0:
          // Set maximum movement speed if it's not already set
          if (_feedrateType != FeedrateType.Rapid)
          {
            CLD.OutStandardFeed(TNCFeedType.ffRapid);
            _feedrateType = FeedrateType.Rapid;
          }
          break;
        case 1 or 2 or 3:
          // If working feedrate is not set, mark it as needing to be set
          if (_feedrateType != FeedrateType.Working)
            _feedrateType = FeedrateType.Unspecified;

          break;
        default:
          throw new ArgumentOutOfRangeException(nameof(register), $"Invalid interpolation command value: G{register.Int}");
      }

      // Set motion type based on command code
      SetMotionType(register.Int);
      // Add deferred motion command
      Commands.Add(CommandType.Move);
      // Cancel active drilling cycle
      _drillingCycles.CancelCycle();
    }

    /// <summary>
    /// Sets the motion type based on command code.
    /// </summary>
    /// <param name="commandCode">Motion command code (0 - rapid, 1 - linear, 2 - CW, 3 - CCW).</param>
    /// <exception cref="ArgumentException">If command code is unknown.</exception>
    private void SetMotionType(int commandCode)
    {
      _motionType = commandCode switch
      {
        0 => MotionType.Rapid,
        1 => MotionType.Linear,
        2 => MotionType.CircularClockwise,
        3 => MotionType.CircularCounterClockwise,
        _ => throw new ArgumentException($"Unknown motion command: G{commandCode}", nameof(commandCode))
      };

      // For circular interpolation, set the mode in the former
      if (commandCode is 2 or 3)
        _circularMotionFormer.SetMode(commandCode == 2 ? TNCCircularMode.cmCW : TNCCircularMode.cmCCW);
    }

    /// <summary>
    /// Processes axis movement (X, Y, Z, A, B, C).
    /// </summary>
    private void CmdAxisMove(INCT_BaseReg register)
    {
      // Record axis movement
      string axisName = register.Name;
      // When working in polar coordinates, change A axis to Y
      if (axisName.Equals("A", StringComparison.OrdinalIgnoreCase) && _interpolationType == InterpolationType.Polar)
        axisName = "Y";

      // Check if the axis exists in the machine schema, if so remember its index
      if (!_machineAxes.IsCorrectAxis(axisName, out int axisIndex))
        return;

      if (_motionType is MotionType.Linear or MotionType.Rapid)
        _linearMotionFormer.SetAxisValue(_isAbsoluteMode, axisIndex, register.Flt);
      // Circular
      else
        _circularMotionFormer.SetEndPoint(_isAbsoluteMode, GetEndPointAxisByReg(axisName), register.Flt);

      _lengthCompensation.SetSpecifiedAxis(axisIndex);
      // Add deferred command
      Commands.Add(CommandType.Move);
    }

    /// <summary>
    /// Gets axis type for circle end point by register name.
    /// </summary>
    /// <param name="axisName">Axis register name.</param>
    /// <returns>Axis type or -1 if axis is not found.</returns>
    private static TNCAxisType GetEndPointAxisByReg(string axisName) => axisName.ToUpper() switch
    {
      "X" => TNCAxisType.axX,
      "Y" => TNCAxisType.axY,
      "A" => TNCAxisType.axY,
      "Z" => TNCAxisType.axZ,
      _ => (TNCAxisType)(-1)
    };

    /// <summary>
    /// Processes arc center (I, J, K).
    /// </summary>
    private void CmdArcCenter(INCT_BaseReg register) =>
      _circularMotionFormer.SetCenterPoint(false, GetCenterPointAxisByReg(register.Name), register.Flt);

    /// <summary>
    /// Gets axis type for circle center by register name.
    /// </summary>
    /// <param name="axisName">Axis register name.</param>
    /// <returns>Axis type or -1 if axis is not found.</returns>
    private static TNCAxisType GetCenterPointAxisByReg(string axisName) => axisName.ToUpper() switch
    {
      "XC" => TNCAxisType.axX,
      "YC" => TNCAxisType.axY,
      "ZC" => TNCAxisType.axZ,
      _ => (TNCAxisType)(-1)
    };

    /// <summary>
    /// Processes arc radius (R).
    /// </summary>
    private void CmdArcRadius(INCT_BaseReg register) =>
      _circularMotionFormer.SetRadius(register.Flt);
    #endregion

    #region Methods for processing plane selection commands (G-code group 2)
    /// <summary>
    /// Processes machining plane selection (G17, G18, G19).
    /// </summary>
    private void CmdPlaneSelection(INCT_BaseReg register)
    {
      TNCPlaneType newPlane = register.Int switch
      {
        17 => TNCPlaneType.ptXY,
        18 => TNCPlaneType.ptZX,
        19 => TNCPlaneType.ptYZ,
        _ => throw new InvalidOperationException("Unknown machining plane value."),
      };

      if (_lastPlane != newPlane)
      {
        CLD.SetCurrentPlane(newPlane);
        _lastPlane = newPlane;
      }
    }
    #endregion

    #region Methods for processing rotation transformation commands (G-code group 5)
    /// <summary>
    /// Processes tilted plane command (G53.1, G68.2, G69).
    /// </summary>
    private void CmdTiltedPlane(INCT_BaseReg register)
    {
      if ((register.Flt == 53.1) && _isTiltedPlaneActive)
        Commands.Add(CommandType.TiltedPlane);
      else if (register.Flt == 68.2)
        _isTiltedPlaneActive = true;
      else if ((register.Flt == 69) && _isTiltedPlaneActive)
      {
        _isTiltedPlaneActive = false;
        Commands.Add(CommandType.TiltedPlane);
      }
    }

    /// <summary>
    /// Dictionary for mapping axis names to their indices in the coordinate system.
    /// </summary>
    private static readonly Dictionary<string, int> axisIndexMap = new(StringComparer.OrdinalIgnoreCase)
    {
      ["X axes CS"] = 1,
      ["Y axes CS"] = 2,
      ["Z axes CS"] = 3,
      ["I Rot CS"] = 4,
      ["J Rot CS"] = 5,
      ["K Rot CS"] = 6
    };

    /// <summary>
    /// Processes shift values (X, Y, Z) and rotation values (I, J, K) for coordinate system axes.
    /// </summary>
    /// <param name="register">Register with coordinate system configuration data.</param>
    private void CmdRotationValue(INCT_BaseReg register)
    {
      if (!axisIndexMap.TryGetValue(register.Name, out int index))
        return;

      if (index <= 3)
      {
        _originShift[index] = register.Flt;
        _originShiftFlags[index] = true;
      }
      else
      {
        _originRotation[index - 3] = register.Flt;
      }
    }
    #endregion

    #region Methods for processing drilling/tapping cycles commands (G-code group 6)
    /// <summary>
    /// Processes drilling cycle (G73, G74, G76, G80-G89).
    /// </summary>
    private void CmdDrillingCycle(INCT_BaseReg register)
    {
      int cycleNumber = register.Int;
      if (cycleNumber == 80)
        _drillingCycles.CancelCycle();
      else if (Array.Exists([73, 74, 76, 81, 82, 83, 84, 85, 86, 87, 88, 89], value => value == cycleNumber))
      {
        _drillingCycles.SetCycleNumber(cycleNumber);
        _drillingCycles.SetAbsoluteDimensionMode(_isAbsoluteMode);
        AddDrillingCycleCommand();
      }
    }

    /// <summary>
    /// Adds a drilling cycle execution command.
    /// </summary>
    /// <returns>ID of the added command.</returns>
    private int AddDrillingCycleCommand() =>
        Commands.Add(CommandType.DrillingCycle, () =>
        {
          // When adding the cycle command, save current point as initial level
          _drillingCycles.GetInitialLevel(GetLastPlane());
        });

    /// <summary>
    /// Processes drilling cycle parameters (X, Y, Z, R, Q, F, K, I, J, P, L, E).
    /// </summary>
    private void CmdCycleParameter(INCT_BaseReg register) =>
      _drillingCycles.SetParameter(register.Name, register.Flt);
    #endregion

    #region Methods for processing units commands (G-code group 8)
    /// <summary>
    /// Processes unit selection (G20, G21).
    /// </summary>
    private void CmdSetUnits(INCT_BaseReg register) =>
      CLD.SetSystemUnits(register.Int == 20 ? TNCSystemMeasure.smImperial : TNCSystemMeasure.smMetrics);
    #endregion

    #region Methods for processing tool radius compensation commands (G-code group 9)
    /// <summary>
    /// Processes tool radius compensation (G40, G41, G42).
    /// </summary>
    private void CmdToolRadiusCompensation(INCT_BaseReg register)
    {
      TNCRadiusCompensationMode mode;
      switch (register.Int)
      {
        case 40: mode = TNCRadiusCompensationMode.rcOff; break;
        case 41: mode = TNCRadiusCompensationMode.rcLeft; break;
        case 42: mode = TNCRadiusCompensationMode.rcRight; break;
        default: return;
      }

      SetToolRadiusCompensation(mode);
    }

    /// <summary>
    /// Sets tool radius compensation mode.
    /// </summary>
    /// <param name="mode">Compensation mode.</param>
    private void SetToolRadiusCompensation(TNCRadiusCompensationMode mode)
    {
      _radiusCompensation.SetCompensationMode(mode);
      if (mode != TNCRadiusCompensationMode.rcOff)
        Commands.InsertBefore(CommandType.Move, CommandType.ToolRadiusCompensation);
    }

    /// <summary>
    /// Processes tool radius offset number (D).
    /// </summary>
    private void CmdToolRadiusOffset(INCT_BaseReg register)
    {
      _radiusCompensation.OffsetNumber = register.Int;
      Commands.InsertBefore(CommandType.Move, CommandType.ToolRadiusCompensation);
    }
    #endregion

    #region Methods for processing tool length compensation commands (G-code group 10)
    /// <summary>
    /// Processes tool length compensation (G43, G43.4, G44, G49).
    /// </summary>
    private void CmdToolLengthCompensation(INCT_BaseReg register)
    {
      (TNCLengthCompensationMode mode, bool rtcp) = register.Flt switch
      {
        43 => (TNCLengthCompensationMode.lcOn, false),
        43.4 => (TNCLengthCompensationMode.lcOn, true),
        44 => (TNCLengthCompensationMode.lcOnNegative, false),
        49 => (TNCLengthCompensationMode.lcOff, _lengthCompensation.IsRTCPModeActive),
        _ => throw new ArgumentOutOfRangeException(nameof(register), $"Invalid tool length compensation command value: G{register.Flt}")
      };

      SetToolLengthCompensation(mode, rtcp);
    }

    /// <summary>
    /// Sets tool length compensation mode.
    /// </summary>
    /// <param name="mode">Compensation mode.</param>
    /// <param name="rtcp">Flag indicating RTCP (Rotating Tool Center Point) mode activity.</param>
    private void SetToolLengthCompensation(TNCLengthCompensationMode mode, bool rtcp)
    {
      _lengthCompensation.SetCompensationMode(mode, rtcp);
      if (mode != TNCLengthCompensationMode.lcOff)
        Commands.InsertBefore(CommandType.Move, CommandType.ToolLengthCompensation);
    }

    /// <summary>
    /// Processes tool length offset number (H).
    /// </summary>
    private void CmdToolLengthOffset(INCT_BaseReg register)
    {
      _lengthCompensation.OffsetNumber = register.Int;
      Commands.InsertBefore(CommandType.Move, CommandType.ToolLengthCompensation);
    }
    #endregion

    #region Methods for processing coordinate system selection commands (G-code group 11)
    /// <summary>
    /// Processes workpiece coordinate system setup WCS [Workpiece Coordinate System] (G54 ~ G59).
    /// </summary>
    private void CmdWorkpieceCoordinateSystem(INCT_BaseReg register)
    {
      _activeWorkpieceCoordinateSystem = register.Flt;
      Commands.InsertBefore(CommandType.Move, CommandType.WorkpieceCoordinateSystem);
    }
    #endregion

    #region Methods for processing coordinate mode commands (G-code group 13)
    /// <summary>
    /// Processes absolute/incremental dimension mode (G90, G91).
    /// </summary>
    private void CmdAbsoluteIncrementalMode(INCT_BaseReg register)
    {
      _isAbsoluteMode = register.Int == 90;
      if (_drillingCycles.IsCycleActive())
        _drillingCycles.SetAbsoluteDimensionMode(_isAbsoluteMode);
    }
    #endregion

    #region Methods for processing feedrate mode commands (G-code group 14)
    /// <summary>
    /// Processes feedrate type (G94, G95).
    /// </summary>
    private void CmdFeedrateType(INCT_BaseReg register) => _isFeedPerMinute = register.Int == 94;
    #endregion

    #region Methods for processing cycle return mode commands (G-code group 15)
    /// <summary>
    /// Processes return level in drilling cycles (G98, G99).
    /// </summary>
    private void CmdCycleReturnLevel(INCT_BaseReg register)
    {
      if (register.Int == 98)
        _drillingCycles.SetReturnLevelInitial();
      if (register.Int == 99)
        _drillingCycles.SetReturnLevelR();
    }
    #endregion

    #region Methods for processing polar interpolation commands (G-code group 18)
    /// <summary>
    /// Processes polar interpolation (G12, G12.1, G13, G13.1).
    /// </summary>
    private void CmdPolarInterpolation(INCT_BaseReg register)
    {
      if (register.Flt is 12 or 12.1)
      {
        _interpolationType = InterpolationType.Polar;
        _polarPlane = TNCPlaneType.ptXY;
        Commands.Add(CommandType.PolarInterpolation);
      }
      else
      {
        _interpolationType = InterpolationType.Cartesian;
        CLD.OutPolarInterpolation(false);
      }

      // Cancel drilling cycle
      _drillingCycles.CancelCycle();
    }
    #endregion

    #region Methods for processing spindle speed control mode commands (G-code group 19)
    /// <summary>
    /// Processes constant spindle speed (G96, G97).
    /// </summary>
    private void CmdConstantSpindleSpeed(INCT_BaseReg register)
    {
      bool isConstantSurfaceSpeed = register.Int == 96;

      _spindle.CSS = isConstantSurfaceSpeed;
      _isFeedPerMinute = !isConstantSurfaceSpeed;

      if (isConstantSurfaceSpeed)
        Commands.Add(CommandType.SpindleControl);
    }

    /// <summary>
    /// Processes spindle speed (S) in CSS mode (G96).
    /// </summary>
    private void CmdSpindleConstantSpeed(INCT_BaseReg register)
    {
      _spindle.Speed = register.Flt;
      Commands.Add(CommandType.SpindleControl);
    }
    #endregion

    #region Methods for processing program control commands
    /// <summary>
    /// Processes program stop (M0).
    /// </summary>
    private void CmdProgramStop() => CLD.AddStop();

    /// <summary>
    /// Processes optional program stop (M01).
    /// </summary>
    private void CmdOperationStop() => CLD.AddOpStop();

    /// <summary>
    /// Processes program end (M02, M30).
    /// </summary>
    private void CmdProgramEnd() => _isEndOfProgram = true;
    #endregion

    #region Methods for processing subprogram commands
    /// <summary>
    /// Processes subprogram call (M98).
    /// </summary>
    private void CmdSubprogramCall()
    {
      // Reset subprogram parameters before call
      _subprogramNumber = -1;
      _subprogramRepetitionCount = -1;
      _subprogramString = string.Empty;

      // Add subprogram call command
      Commands.Add(CommandType.Subprogram);
    }

    /// <summary>
    /// Processes subprogram return (M99).
    /// </summary>
    private void CmdSubprogramReturns() => _programAccessor?.IsEnd();

    /// <summary>
    /// Processes subprogram parameters (P, L).
    /// </summary>
    /// <param name="register">Register with subprogram parameter.</param>
    private void CmdSubprogramParameter(INCT_BaseReg register)
    {
      // Check which subprogram parameter was received
      if (register.Name.Equals("L Sub", StringComparison.OrdinalIgnoreCase))
        _subprogramRepetitionCount = register.Int;  // L - repetition count
      else if (register.Name.Equals("P Sub", StringComparison.OrdinalIgnoreCase))
      {
        _subprogramNumber = register.Int;  // P - subprogram number to call
        _subprogramString = register.Str;  // Save string representation as well
      }
    }
    #endregion

    #region Methods for processing spindle control commands
    /// <summary>
    /// Processes spindle rotation (M03, M04).
    /// </summary>
    private void CmdSpindleRotation(INCT_BaseReg register)
    {
      _spindle.Direction = register.Int == 3;
      _spindle.Command = TNCSpindleCommand.scOn;
      Commands.Add(CommandType.SpindleControl);
    }

    /// <summary>
    /// Processes spindle speed (S) and turns it on.
    /// </summary>
    /// <param name="register">Register with spindle control parameters.</param>
    private void CmdSpindleSpeed(INCT_BaseReg register)
    {
      _spindle.Speed = register.Flt;
      _spindle.Command = TNCSpindleCommand.scOn;
      Commands.Add(CommandType.SpindleControl);
    }

    /// <summary>
    /// Processes spindle stop (M05).
    /// </summary>
    private void CmdSpindleStop()
    {
      _spindle.Command = TNCSpindleCommand.scOff;
      Commands.Add(CommandType.SpindleControl);
    }

    /// <summary>
    /// Processes spindle orientation (M19).
    /// </summary>
    private void CmdSpindleOrient() =>
      // Angle is set in control panel settings, here we output only for visualization
      CLD.AddSpindleOrient(0);
    #endregion

    #region Methods for processing tool change command
    /// <summary>
    /// Processes tool selection (T).
    /// </summary>
    private void CmdToolCall(INCT_BaseReg register)
    {
      BeforeToolChange(register.Int);
      CLD.LoadTool(register.Int);
      AfterToolChange(register.Int);
    }
    #endregion

    #region Methods for processing coolant control commands
    /// <summary>
    /// Processes coolant on/off (M07, M08, M09).
    /// </summary>
    private void CmdCoolant(INCT_BaseReg register) =>
      CLD.AddCoolant(register.Int is 7 or 8, 0);
    #endregion
  }
}