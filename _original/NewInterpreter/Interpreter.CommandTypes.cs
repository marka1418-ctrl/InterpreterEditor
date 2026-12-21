namespace STNCInterpreter
{
  /// <summary>
  /// Command types for the machine control program interpreter.
  /// </summary>
  public static class CommandType
  {
    /// <summary>Movement along machine axes.</summary>
    public const nint Move = 1;
    /// <summary>Tool length compensation.</summary>
    public const nint ToolLengthCompensation = 2;
    /// <summary>Tool radius compensation.</summary>
    public const nint ToolRadiusCompensation = 3;
    /// <summary>Workpiece Coordinate System setup.</summary>
    public const nint WorkpieceCoordinateSystem = 4;
    /// <summary>Origin shift.</summary>
    public const nint OriginShift = 5;
    /// <summary>Drilling cycle.</summary>
    public const nint DrillingCycle = 6;
    /// <summary>Spindle control.</summary>
    public const nint SpindleControl = 7;
    /// <summary>Tilted working plane.</summary>
    public const nint TiltedPlane = 8;
    /// <summary>Subprogram call.</summary>
    public const nint Subprogram = 9;
    /// <summary>Dwell time.</summary>
    public const nint Dwell = 10;
    /// <summary>Polar interpolation.</summary>
    public const nint PolarInterpolation = 11;
    /// <summary>Local Coordinate System setup.</summary>
    public const nint LocalCoordinateSystem = 12;
  }
}
