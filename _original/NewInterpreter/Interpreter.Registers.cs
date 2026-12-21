
namespace STNCInterpreter
{
  public partial class NCInterpreter : AbstractInterpreter
  {
    /// <summary>
    /// Creates registers for machine control program interpretation.
    /// </summary>
    protected override void CreateRegisters()
    {
      _registers = new(CmdAxisMove);
      //==================================================================================================================
      // Preparatory functions (G-codes)
      //==================================================================================================================
      AddNonModalCommands();                  // Group 0 G-codes
      AddMotionCommands();                    // Group 1 G-codes
      AddPlaneSelectionCommands();            // Group 2 G-codes
      AddRotationTransformsCommands();        // Group 5 G-codes
      AddCannedCyclesCommands();              // Group 6 G-codes
      AddUnitsModeCommands();                 // Group 8 G-codes
      AddToolRadiusCompensationCommands();    // Group 9 G-codes
      AddToolLengthCompensationCommands();    // Group 10 G-codes
      AddWCSSelectionCommands();              // Group 11 G-codes
      AddPositioningModeCommands();           // Group 13 G-codes
      AddFeedrateModeCommands();              // Group 14 G-codes
      AddCycleReturnModeCommands();           // Group 15 G-codes
      AddPolarInterpolationCommands();        // Group 18 G-codes
      AddSpindleSpeedModeCommands();          // Group 19 G-codes

      //==================================================================================================================
      // Miscellaneous functions (M-codes)
      //==================================================================================================================
      AddProgramExecutionCommands();
      AddSubProgramExecutionCommands();
      AddSpindleControlCommands();
      AddToolChangeCommands();
      AddCoolantControlCommands();

      AddCustomRegisters();                   // Custom registers, see Interpreter.Custom.cs
    }

    /// <summary>
    /// Initializes registers for processing non-modal commands
    /// </summary>
    private void AddNonModalCommands()
    {
      //==================================================================================================================
      // Dwell command register
      //==================================================================================================================
      _registers.AddRegister("G", "", "DWELL", "Dwell",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, true, false,
        TNCValueAvailType.vatValue, [4], false, _ => CmdDwell());

      //------------------------------------------------------------------------------
      // "Dwell time" parameter for dwell register
      //------------------------------------------------------------------------------
      _registers.AddRegister("", "", "X DWELL", "Dwell time",
        TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
        TNCValueAvailType.vatValue, null, false, CmdSetDwell);

      //==================================================================================================================
      // Local Coordinate System (LCS) register
      //==================================================================================================================
      _registers.AddPrepFunction("G", "LCS", "Local Coordinate System", [52], _ => CmdLocalCoordinateSystem());

      //------------------------------------------------------------------------------
      // "Origin" parameters for Local Coordinate System (LCS) register
      //------------------------------------------------------------------------------
      _registers.AddArgument("", "X LCS", "Local Coordinate system X-axis origin", CmdSetLocalCoordinateSystemOrigin);
      _registers.AddArgument("", "Y LCS", "Local Coordinate system Y-axis origin", CmdSetLocalCoordinateSystemOrigin);
      _registers.AddArgument("", "Z LCS", "Local Coordinate system Z-axis origin", CmdSetLocalCoordinateSystemOrigin);

      //==================================================================================================================
      // Main coordinate system (CS) register
      //==================================================================================================================
      _registers.AddRegister("G", "", "COORDSYS", "Coordinate system selection",
        TNCSign.sgnNoSign, TNCPoint.pntPoint, 2, 1, false, false,
        TNCValueAvailType.vatValue, [53, 92], false, CmdCoordinateSystem);

      //------------------------------------------------------------------------------
      // "Coordinate system shift" parameters for main CS register
      //------------------------------------------------------------------------------
      var shiftAxes = new[]
      {
          ("X CS", "Coordinate system X-axis shift"),
          ("Y CS", "Coordinate system Y-axis shift"),
          ("Z CS", "Coordinate system Z-axis shift")
      };

      foreach (var (name, comment) in shiftAxes)
      {
        _registers.AddRegister("", "", name, comment,
          TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
          TNCValueAvailType.vatValue, null, false, CmdCoordinateShift);
      }
    }

    /// <summary>
    /// Initializes registers for processing motion commands
    /// </summary>
    private void AddMotionCommands()
    {
      //==================================================================================================================
      // Interpolation register
      //==================================================================================================================
      _registers.AddRegister("G", "", "INTERP", "Linear and circular interpolation",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, true, false,
        TNCValueAvailType.vatValue, [0, 1, 2, 3], true, CmdInterpolation);

      //------------------------------------------------------------------------------
      // "Linear and rotary axes" parameters for interpolation register
      //------------------------------------------------------------------------------
      // Linear axes configuration
      var axesConfig = new[]
      {
        ("X", "X", "X-axis coordinate"),
        ("Y", "Y", "Y-axis coordinate"),
        ("Z", "Z", "Z-axis coordinate")
      };

      // Register linear axes
      foreach (var (address, name, comment) in axesConfig)
      {
        _registers.AddRegister(address, name, name, comment,
          TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
          TNCValueAvailType.vatValue, null, false, CmdAxisMove);
      }

      // Rotary axes configuration
      var rotaryAxes = new[]
      {
        ("A", "A", "Rotary axis around X"),
        ("B", "B", "Rotary axis around Y"),
        ("C", "C", "Rotary axis around Z")
      };

      // Register rotary axes
      foreach (var (address, name, comment) in rotaryAxes)
      {
        _registers.AddRegister(address, name, name, comment,
          TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
          TNCValueAvailType.vatValue, null, false, CmdAxisMove);
      }

      //------------------------------------------------------------------------------
      // "Arc center and radius" parameters for circular interpolation register
      //------------------------------------------------------------------------------
      // Arc center registers (I, J, K)
      var centerRegs = new[]
      {
        ("I", "XC", "Arc center offset along X"),
        ("J", "YC", "Arc center offset along Y"),
        ("K", "ZC", "Arc center offset along Z")
      };

      foreach (var (address, name, comment) in centerRegs)
      {
        _registers.AddRegister(address, "", name, comment,
            TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
            TNCValueAvailType.vatValue, null, false, CmdArcCenter);
      }

      // Arc radius register
      _registers.AddRegister("R", "", "RC", "Arc radius",
        TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
        TNCValueAvailType.vatValue, null, false, CmdArcRadius);

      //------------------------------------------------------------------------------
      // "Feedrate" parameter for interpolation register
      //------------------------------------------------------------------------------
      _registers.AddRegister("F", "", "FEED", "Feedrate",
        TNCSign.sgnNoSign, TNCPoint.pntPoint, 4, 3, false, false,
        TNCValueAvailType.vatValue, null, false, CmdFeedrate);
    }

    /// <summary>
    /// Initializes registers for processing plane selection commands
    /// </summary>
    private void AddPlaneSelectionCommands()
    {
      //==================================================================================================================
      // Machining plane selection register
      //==================================================================================================================
      _registers.AddRegister("G", "", "PLANE", "Machining plane selection",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, false, false,
        TNCValueAvailType.vatValue, [17, 18, 19], true, CmdPlaneSelection);
    }

    /// <summary>
    /// Initializes registers for processing rotation transformation commands
    /// </summary>
    private void AddRotationTransformsCommands()
    {
      //==================================================================================================================
      // Plane rotation and tool axis control registers
      //==================================================================================================================
      _registers.AddPrepFunction("G", "GPlaneRot", "Five-axis machining with tilted surface", [53.1, 68.2, 69], CmdTiltedPlane);

      //------------------------------------------------------------------------------
      // "Tilted plane axes" parameters for plane rotation register
      //------------------------------------------------------------------------------
      var axesCS = new[]
      {
          ("X axes CS", "X axis for coordinate system"),
          ("Y axes CS", "Y axis for coordinate system"),
          ("Z axes CS", "Z axis for coordinate system")
      };

      foreach (var (name, comment) in axesCS)
      {
        _registers.AddRegister("", "", name, comment,
          TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
          TNCValueAvailType.vatValue, null, false, CmdRotationValue);
      }

      //------------------------------------------------------------------------------
      // "Euler angles" parameters for plane rotation register
      //------------------------------------------------------------------------------
      var eulerAngles = new[]
      {
          ("I Rot CS", "Euler angle I"),
          ("J Rot CS", "Euler angle J"),
          ("K Rot CS", "Euler angle K")
      };

      foreach (var (name, comment) in eulerAngles)
      {
        _registers.AddRegister("", "", name, comment,
          TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
          TNCValueAvailType.vatValue, null, false, CmdRotationValue);
      }
    }

    /// <summary>
    /// Initializes registers for drilling/tapping cycle commands
    /// </summary>
    private void AddCannedCyclesCommands()
    {
      //==================================================================================================================
      // Drilling/tapping cycle registers
      //==================================================================================================================
      _registers.AddPrepFunction("G", "CYCLE", "Drilling/tapping cycles", [73, 74, 76, 80, 81, 82, 83, 84, 85, 86, 87, 88, 89], CmdDrillingCycle);

      //------------------------------------------------------------------------------
      // Parameters for drilling/tapping cycle registers
      //------------------------------------------------------------------------------
      var cycleParams = new[]
      {
          ("X CYCL", "X coordinate for cycles", TNCPoint.pntAlwaysPoint, 5, 3),
          ("Y CYCL", "Y coordinate for cycles", TNCPoint.pntAlwaysPoint, 5, 3),
          ("Z CYCL", "Z coordinate for cycles", TNCPoint.pntAlwaysPoint, 5, 3),
          ("R CYCL", "R level for cycles", TNCPoint.pntAlwaysPoint, 5, 3),
          ("Q CYCL", "Depth of cut", TNCPoint.pntAlwaysPoint, 3, 1),
          ("F CYCL", "Feedrate for cycles", TNCPoint.pntPoint, 4, 3),
          ("K CYCL", "Clearance distance for G73/G74/G84", TNCPoint.pntPoint, 4, 3),
          ("I CYCL", "X shift for G76/G87", TNCPoint.pntAlwaysPoint, 5, 3),
          ("J CYCL", "Y shift for G76/G87", TNCPoint.pntAlwaysPoint, 5, 3),
          ("P CYCL", "Dwell at bottom/top level", TNCPoint.pntNoPoint, 5, 0),
          ("L CYCL", "Cycle repetition count", TNCPoint.pntAlwaysPoint, 5, 3),
          ("E CYCL", "Full retract parameter for G74/G84", TNCPoint.pntAlwaysPoint, 5, 3)
      };

      foreach (var (name, comment, point, beforePoint, afterPoint) in cycleParams)
      {
        _registers.AddRegister("", "", name, comment,
          TNCSign.sgnMinus, point, beforePoint, afterPoint, false, false,
          TNCValueAvailType.vatValue, null, false, CmdCycleParameter);
      }
    }

    /// <summary>
    /// Initializes registers for processing unit selection commands
    /// </summary>
    private void AddUnitsModeCommands()
    {
      //==================================================================================================================
      // Units of measurement registers
      //==================================================================================================================
      _registers.AddPrepFunction("G", "Units", "Units of measurement", [20, 21], CmdSetUnits);
    }

    /// <summary>
    /// Initializes registers for processing tool radius compensation commands
    /// </summary>
    private void AddToolRadiusCompensationCommands()
    {
      //==================================================================================================================
      // Tool radius compensation register
      //==================================================================================================================
      _registers.AddRegister("G", "", "KORECV", "Tool radius compensation",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 3, 0, false, false,
        TNCValueAvailType.vatValue, [40, 41, 42], true, CmdToolRadiusCompensation);

      //------------------------------------------------------------------------------
      // "Tool radius offset number" parameter for radius compensation register
      //------------------------------------------------------------------------------
      _registers.AddRegister("D", "", "D", "Tool radius offset number",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 3, 0, false, false,
        TNCValueAvailType.vatValue, null, false, CmdToolRadiusOffset);
    }

    /// <summary>
    /// Initializes registers for processing tool length compensation commands
    /// </summary>
    private void AddToolLengthCompensationCommands()
    {
      //==================================================================================================================
      // Tool length compensation register
      //==================================================================================================================
      _registers.AddPrepFunction("G", "KORDL", "Tool length compensation", [43, 43.4, 44, 49], CmdToolLengthCompensation);

      //------------------------------------------------------------------------------
      // "Tool length offset number" parameter for length compensation register
      //------------------------------------------------------------------------------
      _registers.AddRegister("H", "", "H", "Tool length offset number",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 1, 0, true, false,
        TNCValueAvailType.vatValue, null, false, CmdToolLengthOffset);
    }

    /// <summary>
    /// Initializes registers for processing coordinate system selection commands
    /// </summary>
    private void AddWCSSelectionCommands()
    {
      //==================================================================================================================
      // Workpiece coordinate system selection register
      //==================================================================================================================
      _registers.AddPrepFunction("G", "WorkpieceCS", "Workpiece coordinate system selection", [54, 55, 56, 57, 58, 59], CmdWorkpieceCoordinateSystem);
    }

    /// <summary>
    /// Initializes registers for processing coordinate mode commands
    /// </summary>
    private void AddPositioningModeCommands()
    {
      //==================================================================================================================
      // Dimension mode register
      //==================================================================================================================
      _registers.AddRegister("G", "", "GAbsInc", "Absolute/Incremental dimension mode",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, false, false,
        TNCValueAvailType.vatValue, [90, 91], true, CmdAbsoluteIncrementalMode);
    }

    /// <summary>
    /// Initializes registers for processing feedrate mode commands
    /// </summary>
    private void AddFeedrateModeCommands()
    {
      //==================================================================================================================
      // Feedrate mode register
      //==================================================================================================================
      _registers.AddRegister("G", "", "FeedrateType", "Feedrate mode",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, false, false,
        TNCValueAvailType.vatValue, [94, 95], false, CmdFeedrateType);
    }

    /// <summary>
    /// Initializes registers for processing cycle return mode commands
    /// </summary>
    private void AddCycleReturnModeCommands()
    {
      //==================================================================================================================
      // Cycle return mode register
      //==================================================================================================================
      _registers.AddRegister("G", "", "RETLEVEL", "Return level in cycles",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, false, false,
        TNCValueAvailType.vatValue, [98, 99], true, CmdCycleReturnLevel);
    }

    /// <summary>
    /// Initializes registers for processing polar interpolation commands
    /// </summary>
    private void AddPolarInterpolationCommands()
    {
      //==================================================================================================================
      // Polar interpolation register
      //==================================================================================================================
      _registers.AddRegister("G", "", "PolarInterp", "Polar interpolation",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, true, false,
        TNCValueAvailType.vatValue, [12, 12.1, 13, 13.1], true, CmdPolarInterpolation);
    }

    /// <summary>
    /// Initializes registers for processing spindle speed control mode commands
    /// </summary>
    private void AddSpindleSpeedModeCommands()
    {
      //==================================================================================================================
      // Spindle speed control mode register
      //==================================================================================================================
      _registers.AddRegister("G", "", "GCSS", "Constant spindle speed",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 2, 0, false, false,
        TNCValueAvailType.vatValue, [96, 97], false, CmdConstantSpindleSpeed);

      //------------------------------------------------------------------------------
      // "Constant surface speed" parameter for spindle speed control mode register
      //------------------------------------------------------------------------------
      _registers.AddRegister("", "", "SpindleCSS", "Constant surface speed",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 5, 0, false, false,
        TNCValueAvailType.vatValue, null, false, CmdSpindleConstantSpeed);
    }

    /// <summary>
    /// Initializes registers for processing program control commands
    /// </summary>
    private void AddProgramExecutionCommands()
    {
      //==================================================================================================================
      // Program number register
      //==================================================================================================================
      _registers.AddRegister("O", "", "Subprogram", "Subprogram name",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 1, 0, true, false,
        TNCValueAvailType.vatValue, null, true, null);

      //==================================================================================================================
      // Block number register
      //==================================================================================================================
      _registers.AddRegister("N", "", "BlockNum", "Block number",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 4, 0, false, false,
        TNCValueAvailType.vatValue, null, false, null);

      //==================================================================================================================
      // Program control registers
      //==================================================================================================================
      var programRegs = new (string, string, double[], RegisterCommandHandler)[]
      {
          ("MPrStop", "Program stop", [0], _ => CmdProgramStop()),
          ("MOpStop", "Optional program stop", [1], _ => CmdOperationStop()),
          ("MPrEnd", "Program end", [2, 30], _ => CmdProgramEnd())
      };

      foreach (var (name, comment, values, handler) in programRegs)
      {
        _registers.AddRegister("M", "", name, comment,
          TNCSign.sgnNoSign, TNCPoint.pntNoPoint,
          1, 0, true, false,
          TNCValueAvailType.vatValue, values, values.Length > 1, handler);
      }
    }

    /// <summary>
    /// Initializes registers for processing subprogram control commands
    /// </summary>
    private void AddSubProgramExecutionCommands()
    {
      //==================================================================================================================
      // Subprogram control registers
      //==================================================================================================================
      _registers.AddRegister("M", "", "MSubprogramCall", "Subprogram call",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 1, 0, true, false,
        TNCValueAvailType.vatValue, [98], true, _ => CmdSubprogramCall());

      _registers.AddRegister("M", "", "MSubprogramReturns", "Subprogram return",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 1, 0, true, false,
        TNCValueAvailType.vatValue, [99], true, null);

      //------------------------------------------------------------------------------------------------------------------
      // "Subprogram number and repetition count" parameters for subprogram call register
      //------------------------------------------------------------------------------------------------------------------
      _registers.AddRegister("", "", "L Sub", "Subprogram repetition count",
        TNCSign.sgnMinus, TNCPoint.pntNoPoint, 5, 0, false, false,
        TNCValueAvailType.vatValue, null, false, CmdSubprogramParameter);

      _registers.AddRegister("", "", "P Sub", "Subprogram number to call",
        TNCSign.sgnMinus, TNCPoint.pntAlwaysPoint, 5, 3, false, false,
        TNCValueAvailType.vatValue, null, false, CmdSubprogramParameter);
    }

    /// <summary>
    /// Initializes registers for processing spindle control commands
    /// </summary>
    private void AddSpindleControlCommands()
    {
      //==================================================================================================================
      // Spindle control registers
      //==================================================================================================================
      var spindleRegs = new (string, string, string, int, double[], RegisterCommandHandler)[]
      {
        ("M", "MSpRot", "Spindle rotation", 1, [3, 4], CmdSpindleRotation),
        ("M", "MSpStop", "Spindle stop", 1, [5], _ => CmdSpindleStop()),
        ("M", "MOrient", "Spindle orientation", 3, [19], _ => CmdSpindleOrient())
      };

      foreach (var (addr, name, comment, beforePoint, values, handler) in spindleRegs)
      {
        _registers.AddRegister(addr, "", name, comment,
          TNCSign.sgnNoSign, TNCPoint.pntNoPoint, beforePoint, 0, true, false,
          TNCValueAvailType.vatValue, values, values.Length > 1, handler);
      }

      //------------------------------------------------------------------------------------------------------------------
      // "Spindle speed" parameter for spindle rotation register
      //------------------------------------------------------------------------------------------------------------------
      _registers.AddRegister("S", "", "Spindle", "Spindle speed (RPM)",
        TNCSign.sgnMinus, TNCPoint.pntNoPoint, 4, 0, false, false,
        TNCValueAvailType.vatValue, null, false, CmdSpindleSpeed);
    }

    /// <summary>
    /// Initializes registers for processing tool change commands
    /// </summary>
    private void AddToolChangeCommands()
    {
      //==================================================================================================================
      // Tool change registers
      //==================================================================================================================
      _registers.AddRegister("M", "", "MChgTool", "Tool change",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 1, 0, true, false,
        TNCValueAvailType.vatValue, [6], false, null);

      //------------------------------------------------------------------------------------------------------------------
      // "Tool selection" parameter for tool change register
      //------------------------------------------------------------------------------------------------------------------
      _registers.AddRegister("T", "", "Tool", "Tool selection",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 4, 0, false, false,
        TNCValueAvailType.vatValue, null, false, CmdToolCall);
    }

    /// <summary>
    /// Initializes registers for processing coolant control commands
    /// </summary>
    private void AddCoolantControlCommands()
    {
      //==================================================================================================================
      // Coolant control register
      //==================================================================================================================
      _registers.AddRegister("M", "", "MCoolant", "Coolant control",
        TNCSign.sgnNoSign, TNCPoint.pntNoPoint, 1, 0, false, false,
        TNCValueAvailType.vatValue, [7, 8, 9], true, CmdCoolant);
    }
  }
}