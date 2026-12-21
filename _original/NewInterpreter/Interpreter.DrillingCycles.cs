namespace STNCInterpreter
{
  /// <summary>
  /// Class implementing drilling cycle logic.
  /// Responsible for calculating drilling cycle parameters, determining cycle type, calculating levels, and creating the drilling toolpath.
  /// </summary>
  public class DrillingCycles
  {
    //==================================================================================================================
    // Interfaces for working with equipment and interacting with toolpath data
    //==================================================================================================================
    private INCT_DrillingCycleFormer _cycleFormer;
    private INCT_DrillingCycleWithShiftFormer _shiftCycleFormer;
    private INCT_PeckDrillingCycleFormer _peckCycleFormer;

    private INCT_CLData _clData;
    private INCT_Equipment _equipment;
    private TNCDCAxisIndexes _axisIndexes;
    private Spindle _spindle;

    //==================================================================================================================
    // Drilling cycle parameters
    //==================================================================================================================
    private double _cycleNumber;
    private bool _absoluteDimensionMode;

    //==================================================================================================================
    // Hole center
    //==================================================================================================================
    private Point3D _originalCenterPoint, _centerPoint = Point3D.Zero;
    private Point3DFlags _changedAxisFlags;

    //==================================================================================================================
    // Drilling level parameters
    //==================================================================================================================
    private TNCReturnLevel _returnLevelMode;
    private PersistentNullable<double> _rapidLevelR;
    private double _bottomLevelZ;
    private Point3D _initialPoint = Point3D.Zero;
    private double _initialLevelZ;

    //==================================================================================================================
    // Motion parameters
    //==================================================================================================================
    private double _feedrate;
    /// <summary>
    /// Feedrate mode flag: <c>true</c> = mm/min, <c>false</c> = mm/rev
    /// </summary>
    private bool _isMillimetersPerMinute;

    //==================================================================================================================
    // Additional drilling cycle parameters
    //==================================================================================================================
    /// <summary>
    /// Dwell time
    /// </summary>
    private double _dwellTime;
    /// <summary>
    /// Shift value
    /// </summary>
    private double _shiftValue;
    /// <summary>
    /// Depth of cut per pass
    /// </summary>
    private double _depthOfCut;
    /// <summary>
    /// Clearance distance
    /// </summary>
    private double _clearance;

    /// <summary>
    /// Cycle repetition count
    /// </summary>
    private int _cycleCount;

    /// <summary>
    /// Returns the change flag value for the specified axis.
    /// Axes are numbered: 1 – X, 2 – Y, 3 – Z.
    /// </summary>
    /// <param name="axis">Axis number (1, 2, or 3).</param>
    /// <returns><c>True</c> if the flag is set, otherwise <c>false</c>.</returns>
    private bool IsAxisChanged(int axis) =>
        axis switch
        {
          >= 1 and <= 3 => _changedAxisFlags[axis],
          _ => throw new ArgumentOutOfRangeException(nameof(axis), "Axis must be 1, 2, or 3.")
        };

    /// <summary>
    /// Sets or resets the change flag for the specified axis.
    /// </summary>
    /// <param name="axis">Axis number (1, 2, or 3).</param>
    /// <param name="value">New flag value.</param>
    private void SetAxisChanged(int axis, bool value)
    {
      _changedAxisFlags[axis] = axis switch
      {
        >= 1 and <= 3 => value,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), "Axis must be 1, 2, or 3."),
      };
    }

    /// <summary>
    /// Resets all axis change flags.
    /// </summary>
    private void ResetChangedAxisFlags() => _changedAxisFlags.Reset();

    /// <summary>
    /// Gets the index of the axis perpendicular to the specified plane
    /// </summary>
    /// <param name="plane">Plane type (XY, ZX, YZ)</param>
    /// <returns>Axis index (1=X, 2=Y, 3=Z)</returns>
    /// <exception cref="ArgumentException">If an unknown plane is specified.</exception>
    private static int GetPerpendicularAxisToPlane(TNCPlaneType plane)
    {
      return plane switch
      {
        TNCPlaneType.ptXY => (int)TNCAxisType.axZ,   // Z-axis is perpendicular to XY
        TNCPlaneType.ptZX => (int)TNCAxisType.axY,   // Y-axis is perpendicular to ZX
        TNCPlaneType.ptYZ => (int)TNCAxisType.axX,   // X-axis is perpendicular to YZ
        _ => throw new ArgumentException("Unsupported machining plane:", nameof(plane))
      };
    }

    /// <summary>
    /// Calculates hole center coordinates and drilling levels considering axis changes.
    /// </summary>
    /// <param name="plane">Current machining plane.</param>
    private void CalculateCenterPointAndLevels(TNCPlaneType plane)
    {
      int perpendicularAxis = GetPerpendicularAxisToPlane(plane);

      // If the coordinate along the perpendicular axis was changed, save it as the drilling level
      if (IsAxisChanged(perpendicularAxis))
        _bottomLevelZ = _originalCenterPoint[perpendicularAxis];

      // Initially, the hole center equals the original point
      _centerPoint = _originalCenterPoint;

      if (_absoluteDimensionMode)
      {
        // In absolute mode, if hole center coordinates are not specified, use the current position
        for (int i = 1; i <= 3; i++)
        {
          if (!_changedAxisFlags[i] && (i != perpendicularAxis))
            _centerPoint[i] = _initialPoint[i];
        }

        // Use the initial level for the perpendicular coordinate
        _centerPoint[perpendicularAxis] = _initialLevelZ;
      }
      else
      {
        // In incremental mode, recalculate the coordinates
        if (_rapidLevelR.HasValue)
          _rapidLevelR = _initialLevelZ + _rapidLevelR;           // recalculate R level
        if (IsAxisChanged(perpendicularAxis))              // recalculate Z level if it was provided in the CNC program
          _bottomLevelZ = _rapidLevelR.Value + _bottomLevelZ;

        // In incremental mode, zero out coordinates that weren't changed
        SetAxisChanged(perpendicularAxis, false);   // recalculate hole center
        for (int i = 1; i <= 3; i++)
        {
          if (!_changedAxisFlags[i])
            _centerPoint[i] = 0;
        }
      }

      ResetChangedAxisFlags();
    }

    /// <summary>
    /// Sets the original hole center value for the specified axis and marks the axis as changed.
    /// </summary>
    /// <param name="axis">Axis index (1 - X, 2 - Y, 3 - Z).</param>
    /// <param name="value">New coordinate value.</param>
    private void SetOriginalCenterPoint(int axis, double value)
    {
      _originalCenterPoint[axis] = value;
      SetAxisChanged(axis, true);
    }

    /// <summary>
    /// Determines drilling cycle type based on the cycle number.
    /// </summary>
    /// <returns>Drilling cycle type.</returns>
    /// <exception cref="ArgumentException">If the cycle number is unknown.</exception>
    private TNCDrillingCycleType DetermineCycleType() => _cycleNumber switch
    {
      // Simple drilling cycles
      74 or 81 or 82 or 84 or 85 or 86 or 88 or 89 => TNCDrillingCycleType.dctSimple,
      // Drilling cycles with shift
      76 or 87 => TNCDrillingCycleType.dctWithShift,
      // Peck drilling cycles
      73 or 83 => TNCDrillingCycleType.dctPeck,
      _ => throw new ArgumentException($"Unknown drilling cycle number: {_cycleNumber}")
    };

    /// <summary>
    /// Determines the top drilling level for feed movement depending on return mode.
    /// </summary>
    /// <returns>Top level value.</returns>
    private double GetTopLevel() => _returnLevelMode == TNCReturnLevel.rlLevelInit || _cycleNumber == 87 ? _initialLevelZ : _rapidLevelR.Value;

    /// <summary>
    /// Configures parameters for the shift drilling cycle former
    /// </summary>
    private void ConfigureShiftCycleFormerParameters()
    {
      _shiftCycleFormer = _cycleFormer as INCT_DrillingCycleWithShiftFormer;
      if (_shiftCycleFormer == null)
        return;

      _shiftCycleFormer.SetShiftByOneAxis(_shiftValue);
      _shiftCycleFormer.ShiftPathSet = 1 << (byte)TNCShiftPath.spReturnToRapidLevel;
      if (_cycleNumber == 87)
        _shiftCycleFormer.ShiftPathSet |= (1 << (byte)TNCShiftPath.spMoveToRapidLevel | 1 << (byte)TNCShiftPath.spReturnToTopLevel);
    }

    /// <summary>
    /// Configures parameters for the peck drilling cycle former.
    /// </summary>
    private void ConfigurePeckCycleFormerParameters()
    {
      _peckCycleFormer = _cycleFormer as INCT_PeckDrillingCycleFormer;
      if (_peckCycleFormer == null)
        return;

      _peckCycleFormer.StartLevel = _rapidLevelR.Value;
      _peckCycleFormer.DepthOfCut = _depthOfCut;
      _peckCycleFormer.DegressionType = TNCDegressionType.dtNone;
      _peckCycleFormer.Degression = 0;
      // Determine full retract mode based on cycle type
      _peckCycleFormer.FullReturn = _cycleNumber is 83;
      _peckCycleFormer.MinDepthOfCut = 0;
      _peckCycleFormer.RetractionType = GetRetractionType();
      _peckCycleFormer.Retraction = GetRetraction();
      _peckCycleFormer.ClearanceType = GetClearanceType();
      _peckCycleFormer.Clearance = GetClearance();
      _peckCycleFormer.SameLastSteps = 0;
    }

    /// <summary>
    /// Determines retraction type for peck drilling.
    /// </summary>
    /// <returns>Retraction type.</returns>
    private TNCRetractionType GetRetractionType() => _cycleNumber is 73 or 74 or 84 ? TNCRetractionType.rtValue : TNCRetractionType.rtNone;

    /// <summary>
    /// Determines retraction value for peck drilling.
    /// </summary>
    /// <returns>Retraction value or 0 if retraction is not used.</returns>
    private double GetRetraction() => _cycleNumber is 73 or 74 or 84 ? _clearance : 0;

    /// <summary>
    /// Determines clearance type for peck drilling.
    /// </summary>
    /// <returns>Clearance type.</returns>
    private TNCClearanceType GetClearanceType() => _cycleNumber == 83 ? TNCClearanceType.ctValue : TNCClearanceType.ctNone;

    /// <summary>
    /// Determines clearance value for peck drilling.
    /// </summary>
    /// <returns>Clearance value or 0 if not used.</returns>
    private double GetClearance() => _cycleNumber == 83 ? _clearance : 0;

    /// <summary>
    /// Constructor for the <see cref="DrillingCycles"/> class.
    /// Initializes default cycle parameter values.
    /// </summary>
    public DrillingCycles()
    {
      _cycleNumber = -1;
      _returnLevelMode = TNCReturnLevel.rlLevelInit;

      _originalCenterPoint = Point3D.Zero;
      _initialLevelZ = 0;
      _bottomLevelZ = 0;
      _rapidLevelR = 0;
      _feedrate = 0;
      _cycleCount = 1;
      _shiftValue = 0;
      _clearance = 0.1;

      SetAbsoluteDimensionMode(true);
    }

    /// <summary>
    /// Destructor for the <see cref="DrillingCycles"/> class, releasing references to interfaces.
    /// </summary>
    ~DrillingCycles()
    {
      _cycleFormer = null;
      _shiftCycleFormer = null;
      _peckCycleFormer = null;
      _clData = null;
      _equipment = null;
    }

    /// <summary>
    /// Initializes the drilling cycle object with necessary interfaces and data.
    /// </summary>
    /// <param name="cldata">Interface for interacting with toolpath data.</param>
    /// <param name="equipment">Interface for working with machine equipment</param>
    /// <param name="spindle">Spindle information.</param>
    /// <param name="axisIndexes">Machine axis indexes.</param>
    public void Initialize(INCT_CLData cldata, INCT_Equipment equipment, Spindle spindle, TNCDCAxisIndexes axisIndexes)
    {
      _clData = cldata ?? throw new ArgumentNullException(nameof(cldata));
      _equipment = equipment ?? throw new ArgumentNullException(nameof(equipment));
      _spindle = spindle ?? throw new ArgumentNullException(nameof(spindle));
      _axisIndexes = axisIndexes;
    }

    /// <summary>
    /// Sets absolute or incremental coordinate mode for the cycle.
    /// </summary>
    /// <param name="absoluteDimensionMode"><c>True</c> for absolute mode, otherwise <c>false</c>.</param>
    public void SetAbsoluteDimensionMode(bool absoluteDimensionMode)
    {
      _absoluteDimensionMode = absoluteDimensionMode;
      ResetChangedAxisFlags();
    }

    /// <summary>
    /// Sets the current drilling cycle number. Cancels the current cycle if active.
    /// </summary>
    /// <param name="cycleNumber">Cycle number.</param>
    public void SetCycleNumber(double cycleNumber)
    {
      CancelCycle();
      _cycleNumber = cycleNumber;
    }

    /// <summary>
    /// Sets drilling cycle parameters based on the register.
    /// Updates corresponding parameters depending on the register name.
    /// </summary>
    /// <param name="registerName">Register name.</param>
    /// <param name="value">Parameter value.</param>
    public void SetParameter(string registerName, double value)
    {
      switch (registerName.ToUpperInvariant())
      {
        case "X CYCL": SetOriginalCenterPoint(1, value); break;   // One of these parameters
        case "Y CYCL": SetOriginalCenterPoint(2, value); break;   // is the Z parameter
        case "Z CYCL": SetOriginalCenterPoint(3, value); break;   // depending on the current plane
        case "R CYCL": _rapidLevelR = value; break;
        case "F CYCL": _feedrate = value; break;
        case "K CYCL": _cycleCount = (int)Math.Truncate(value); break;
        case "P CYCL": _dwellTime = value; break;
        case "Q CYCL" when DetermineCycleType() == TNCDrillingCycleType.dctPeck:
          _depthOfCut = value; break;
      }
    }

    /// <summary>
    /// Sets return to initial level mode (G98).
    /// </summary>
    public void SetReturnLevelInitial() => _returnLevelMode = TNCReturnLevel.rlLevelInit;

    /// <summary>
    /// Sets return to R level mode (G99).
    /// </summary>
    public void SetReturnLevelR() => _returnLevelMode = TNCReturnLevel.rlLevelR;

    /// <summary>
    /// Gets the initial level value for the current plane
    /// </summary>
    /// <param name="plane">Current machining plane.</param>
    public void GetInitialLevel(TNCPlaneType plane)
    {
      // Save current coordinates as initial point
      _initialPoint[1] = _clData.GetAxisValue(_axisIndexes.X);
      _initialPoint[2] = _clData.GetAxisValue(_axisIndexes.Y);
      _initialPoint[3] = _clData.GetAxisValue(_axisIndexes.Z);

      // Remember initial level as coordinate on the axis perpendicular to the plane
      _initialLevelZ = _initialPoint[GetPerpendicularAxisToPlane(plane)];
    }

    /// <summary>
    /// Returns the drilling cycle active flag.
    /// </summary>
    /// <returns><c>True</c> if cycle is active, otherwise <c>false</c>.</returns>
    public bool IsCycleActive() => _cycleNumber != -1;

    /// <summary>
    /// Executes a drilling cycle with the specified parameters.
    /// On first call, creates a cycle object, then calculates parameters and builds the working toolpath.
    /// </summary>
    /// <param name="plane">Current machining plane.</param>
    /// <param name="feedrate">Specified feedrate.</param>
    /// <param name="isMPM">Feedrate mode flag.</param>
    public void ExecuteCycle(TNCPlaneType plane, double feedrate, bool isMPM)
    {
      // If first cycle call
      if (_cycleFormer == null)
      {
        // Create cycle former of appropriate type
        _cycleFormer = _clData.CreateDrillingCycleFormer(DetermineCycleType()) as INCT_DrillingCycleFormer;

        // Configure cycle former
        if (_cycleFormer != null)
        {
          // Configure basic cycle parameters
          _cycleFormer.AxisIndexes = _axisIndexes;  // Axis indexes for conditional X,Y,Z
          _cycleFormer.Plane = plane;               // Current plane
          _cycleFormer.Events = DrillingCycleEventHandler.CreateEvent(_cycleNumber, this); // Cycle event handler
        }
      }

      if (_cycleFormer != null)
      {
        // Calculate center point and levels
        CalculateCenterPointAndLevels(plane);

        // Configure cycle parameters
        _cycleFormer.HoleCenter = _centerPoint;                       // Hole center coordinates
        _cycleFormer.HoleCenterMode = _absoluteDimensionMode;         // Positioning mode: absolute or incremental
        _cycleFormer.RapidLevel = (double)_rapidLevelR;
        _cycleFormer.BottomLevel = _bottomLevelZ;
        _cycleFormer.TopLevel = GetTopLevel();
        _cycleFormer.Feedrate = _feedrate > 0 ? _feedrate : feedrate; // Use cycle-specific feedrate if available
        _cycleFormer.MPM = isMPM;
        _isMillimetersPerMinute = isMPM;
        _cycleFormer.Count = _cycleCount;

        // Configure additional parameters depending on cycle type
        TNCDrillingCycleType cycleType = DetermineCycleType();
        if (cycleType == TNCDrillingCycleType.dctWithShift)
          ConfigureShiftCycleFormerParameters();

        if (cycleType == TNCDrillingCycleType.dctPeck)
          ConfigurePeckCycleFormerParameters();

        // Execute the cycle
        _cycleFormer.MakeWorkpath();

        _cycleCount = 1;                // Reset repetition counter and R parameter for next cycle
        _rapidLevelR.HasValue = false;  // Reset the R level assignment flag
      }
    }

    /// <summary>
    /// Cancels the current drilling cycle.
    /// </summary>
    public void CancelCycle()
    {
      _shiftCycleFormer = null;
      _peckCycleFormer = null;
      _cycleFormer = null;
      _cycleNumber = -1;
    }
    //==================================================================================================================
    // Properties
    //==================================================================================================================
    /// <summary>
    /// Returns spindle information used in the cycle.
    /// </summary>
    public Spindle Spindle => _spindle;
    /// <summary>
    /// Gets the dwell time for cycles with dwell
    /// </summary>
    public double DwellTime => _dwellTime;
    /// <summary>
    /// Returns the current cycle former interface.
    /// </summary>
    public INCT_DrillingCycleFormer Former => _cycleFormer;
    /// <summary>
    /// Returns the shift cycle former interface.
    /// </summary>
    public INCT_DrillingCycleWithShiftFormer ShiftFormer => _shiftCycleFormer;
    /// <summary>
    /// Returns the cycle repetition count.
    /// </summary>
    public int CycleCount => _cycleCount;
    /// <summary>
    /// Returns the interface for interacting with toolpath data.
    /// </summary>
    public INCT_CLData CLData => _clData;
    /// <summary>
    /// Returns the absolute positioning mode flag.
    /// </summary>
    public bool AbsDimMode => _absoluteDimensionMode;
    /// <summary>
    /// Returns the rapid traverse level value.
    /// </summary>
    public double? RapidLevelR => _rapidLevelR;
  }
}
