namespace STNCInterpreter
{
  /// <summary>
  /// Base class for drilling cycle event handlers.
  /// Provides common functionality and interface for all cycle types.
  /// </summary>
  /// <remarks>
  /// Constructor for the base drilling cycle event handler class.
  /// </remarks>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public abstract class DrillingCycleEventHandler(DrillingCycles drillingCyclesHelper) : INCT_DrillingCycleEvents
  {
    /// <summary>
    /// Field storing the reference to the drilling cycle object
    /// </summary>
    private readonly DrillingCycles _drillingCyclesHelper = drillingCyclesHelper ?? throw new ArgumentNullException(nameof(drillingCyclesHelper));

    /// <summary>
    /// Creates an event handler instance for the specified drilling cycle number.
    /// </summary>
    /// <param name="cycleNumber">Cycle number (G-code).</param>
    /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that will be used by the handler.</param>
    /// <returns>Instance of a class implementing <see cref="INCT_DrillingCycleEvents"/> for the specified cycle, or <c>null</c> if the cycle is not supported.</returns>
    /// <exception cref="NotSupportedException">If an unknown cycle number is specified.</exception>
    public static INCT_DrillingCycleEvents CreateEvent(double cycleNumber, DrillingCycles drillingCyclesHelper)
    {
      ArgumentNullException.ThrowIfNull(drillingCyclesHelper);

      return cycleNumber switch
      {
        73 => new G73HighSpeedPeckDrillingCycleEventHandler(drillingCyclesHelper),
        74 => new G74LeftHandTappingCycleEventHandler(drillingCyclesHelper),
        76 => new G76FineBoreCycleEventHandler(drillingCyclesHelper),
        81 => new G81DrillingCycleEventHandler(drillingCyclesHelper),
        82 => new G82DrillingWithDwellCycleEventHandler(drillingCyclesHelper),
        83 => new G83PeckDrillingCycleEventHandler(drillingCyclesHelper),
        84 => new G84TappingCycleEventHandler(drillingCyclesHelper),
        85 => new G85BoringCycleEventHandler(drillingCyclesHelper),
        86 => new G86BoringCycleWithSpindleStopEventHandler(drillingCyclesHelper),
        87 => new G87BackBoringCycleEventHandler(drillingCyclesHelper),
        88 => new G88BoringCycleWithManualRetractEventHandler(drillingCyclesHelper),
        89 => new G89BoringCycleWithDwellEventHandler(drillingCyclesHelper),
        _ => throw new NotSupportedException($"Cycle G{cycleNumber} is not supported"),
      };
    }

    /// <summary>
    /// Executed before movement in the drilling cycle
    /// </summary>
    /// <param name="moveType">Type of movement in the cycle</param>
    /// <param name="point">Movement destination point</param>
    /// <param name="feedType">Feed type</param>
    public virtual void BeforeMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // By default, no actions are performed before movement.
    }

    /// <summary>
    /// Called during movement in the drilling cycle,
    /// allows modifying movement parameters or handling it independently
    /// </summary>
    /// <param name="moveType">Type of movement in the cycle</param>
    /// <param name="point">Movement destination point (may be modified)</param>
    /// <param name="feedType">Feed type (may be modified)</param>
    /// <param name="handled">Flag indicating that the movement was handled</param>
    public virtual void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      // By default, we consider that the movement is not handled by a specific handler.
      handled = false;
    }

    /// <summary>
    /// Executed after movement in the drilling cycle
    /// </summary>
    /// <param name="moveType">Type of movement in the cycle</param>
    /// <param name="point">Point to which the movement was performed</param>
    /// <param name="feedType">Feed type with which the movement was performed</param>
    public virtual void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // By default, no actions are performed after movement.
    }

    /// <summary>
    /// Provides access to the drilling cycle data.
    /// </summary>
    public DrillingCycles DrillingCycles => _drillingCyclesHelper;

    /// <summary>
    /// Checks if two 3D points are equal.
    /// </summary>
    /// <param name="p1">First point.</param>
    /// <param name="p2">Second point.</param>
    /// <returns><c>True</c> if all coordinates are equal, otherwise <c>false</c>.</returns>
    public static bool IsEqualPoint(TNC3DPoint p1, TNC3DPoint p2) => (p1.X == p2.X) && (p1.Y == p2.Y) && (p1.Z == p2.Z);

    /// <summary>
    /// Checks if two 3D points differ.
    /// </summary>
    /// <param name="p1">First point.</param>
    /// <param name="p2">Second point.</param>
    /// <returns><c>True</c> if at least one coordinate differs, otherwise <c>false</c>.</returns>
    public static bool IsNotEqualPoint(TNC3DPoint p1, TNC3DPoint p2) => (p1.X != p2.X) || (p1.Y != p2.Y) || (p1.Z != p2.Z);
  }

  /// <summary>
  /// Event handler for G73 high-speed peck drilling cycle (intermittent drilling with rapid retraction).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G73HighSpeedPeckDrillingCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // If the coordinates of the previous rapid traverse point don't match the coordinates of the return point
      if (IsNotEqualPoint(DrillingCycles.Former.RapidPoint, DrillingCycles.Former.TopPoint))
        // If when returning to the rapid traverse level, the previous rapid traverse point is reached
        if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel && IsEqualPoint(point, DrillingCycles.Former.RapidPoint))
          handled = true; // Skip return to rapid traverse level if we're already at this point.

      // If retracting to the current cutting level (chip breaking)
      if (moveType == TNCDrillingCycleMoveType.mtPeckMoveToRetractionLevel)
        feedType = TNCFeedType.ffWorking; // Set working feed rate.
    }
  }

  /// <summary>
  /// Event handler for G74 left-hand tapping cycle (tapping with spindle stop).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G74LeftHandTappingCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void BeforeMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // Before moving to the next cutting depth (next iteration)
      if (moveType == TNCDrillingCycleMoveType.mtPeckMoveToNextDepthLevel)
      {
        DrillingCycles.Spindle.StartSpindle(false);  // Start spindle rotation counterclockwise.
        DrillingCycles.Former.MPM = false;           // Set feed mode to mm/rev.
      }
    }

    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      switch (moveType)
      {
        // When reaching the bottom point (hole bottom)
        case TNCDrillingCycleMoveType.mtMoveToBottomLevel:
          DrillingCycles.Spindle.StartSpindle(false);  // Start spindle rotation counterclockwise.
          DrillingCycles.Former.MPM = false;           // Set feed mode to mm/rev.
          break;

        // When returning to the rapid traverse level or
        case TNCDrillingCycleMoveType.mtReturnToRapidLevel:
        // When returning to the rapid traverse level in the current iteration (chip evacuation) or
        case TNCDrillingCycleMoveType.mtPeckReturnToRapidLevel:
        // When retracting to current cutting level (chip breaking).
        case TNCDrillingCycleMoveType.mtPeckMoveToRetractionLevel:
          DrillingCycles.Spindle.StartSpindle(true);   // Start spindle rotation clockwise.
          DrillingCycles.Former.MPM = false;           // Set feed mode to mm/rev.
          feedType = TNCFeedType.ffWorking;            // Set working feed rate
          break;
      }
    }
  }

  /// <summary>
  /// Event handler for G76 fine boring cycle (precision boring with orientation).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G76FineBoreCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // If when returning to the rapid traverse level, the coordinates of the rapid traverse point with shift are reached
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel && IsEqualPoint(point, DrillingCycles.ShiftFormer.ShiftRapidPoint))
      {
        // Return to the return point with shift
        point = DrillingCycles.ShiftFormer.ShiftTopPoint;
        return;
      }

      // If when returning to the rapid traverse level
      if ((moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel) &&
          (IsEqualPoint(point, DrillingCycles.Former.RapidPoint) ||            // the coordinates of the rapid traverse point are reached or
           IsEqualPoint(point, DrillingCycles.ShiftFormer.ShiftRapidPoint)))   // the coordinates of the rapid traverse point with shift are reached
        handled = true; // Skip movement, preventing further default handling.
    }

    /// <inheritdoc />
    public override void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // After reaching the bottom point (hole bottom)
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel)
        DrillingCycles.CLData.AddDelay(DrillingCycles.DwellTime); // Add a dwell time

      // If after reaching the bottom point (hole bottom) the coordinates of the current point match the coordinates of the bottom point
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel && IsEqualPoint(point, DrillingCycles.Former.BottomPoint))
        DrillingCycles.Spindle.OrientSpindle(0);                 // Orient the spindle to 0 degrees.
    }
  }

  /// <summary>
  /// Event handler for G81 center drilling cycle (simple drilling).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G81DrillingCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // If returning to the rapid traverse level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel)
        handled = true;  // Skip return to rapid level, go directly to top level.
    }
  }

  /// <summary>
  /// Event handler for G82 drilling with dwell cycle (drilling with dwell at the bottom).
  /// </summary>
  public class G82DrillingWithDwellCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // If returning to the rapid traverse level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel)
        handled = true; // Skip return to rapid level, go directly to top level.
    }

    /// <inheritdoc />
    public override void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // After reaching the bottom point (hole bottom)
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel)
        DrillingCycles.CLData.AddDelay(DrillingCycles.DwellTime); // Add a dwell time
    }
  }

  /// <summary>
  /// Event handler for G83 deep hole drilling cycle (deep drilling with intermittent chip evacuation).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G83PeckDrillingCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // If the coordinates of the previous rapid traverse point don't match the coordinates of the return point
      if (IsNotEqualPoint(DrillingCycles.Former.RapidPoint, DrillingCycles.Former.TopPoint))
        // If when returning to the rapid traverse level, the previous rapid traverse point is reached
        if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel && IsEqualPoint(point, DrillingCycles.Former.RapidPoint))
          handled = true; // Skip return to rapid traverse level if we're already at this point.
    }
  }

  /// <summary>
  /// Event handler for G84 tapping cycle (tapping with spindle reversal).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G84TappingCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void BeforeMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // Before moving to the next cutting depth (next iteration)
      if (moveType == TNCDrillingCycleMoveType.mtPeckMoveToNextDepthLevel)
      {
        DrillingCycles.Spindle.StartSpindle(true);  // Start spindle rotation clockwise.
        DrillingCycles.Former.MPM = false;          // Set feed mode to mm/rev.
      }
    }

    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      switch (moveType)
      {
        // When reaching the bottom point (hole bottom)
        case TNCDrillingCycleMoveType.mtMoveToBottomLevel:
          DrillingCycles.Spindle.StartSpindle(true);  // Start spindle rotation clockwise.
          DrillingCycles.Former.MPM = false;          // Set feed mode to mm/rev.
          break;

        // When returning to the rapid traverse level or
        case TNCDrillingCycleMoveType.mtReturnToRapidLevel:
        // When returning to the rapid traverse level in the current iteration (chip evacuation) or
        case TNCDrillingCycleMoveType.mtPeckReturnToRapidLevel:
        // When retracting and returning to the current cutting level (chip breaking).
        case TNCDrillingCycleMoveType.mtPeckMoveToRetractionLevel:
          DrillingCycles.Spindle.StartSpindle(false);  // Start spindle rotation counterclockwise.
          DrillingCycles.Former.MPM = false;           // Set feed mode to mm/rev.
          feedType = TNCFeedType.ffWorking;            // Set working feed rate
          break;
      }
    }
  }

  /// <summary>
  /// Event handler for G85 boring cycle (boring with feed rate on return).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G85BoringCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // If returning to the rapid traverse level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel)
        feedType = TNCFeedType.ffWorking;  // Set working feed rate instead of rapid
    }
  }

  /// <summary>
  /// Event handler for G86 boring cycle (boring with spindle stop).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G86BoringCycleWithSpindleStopEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // When returning to the rapid traverse level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel)
        handled = true; // Skip return to rapid level, go directly to top level.
    }

    /// <inheritdoc />
    public override void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // After reaching the bottom point (hole bottom)
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel)
        DrillingCycles.Spindle.StopSpindle();  // Stop spindle rotation.

      // After returning to the return level (top level)
      if (moveType == TNCDrillingCycleMoveType.mtReturnToTopLevel)
        DrillingCycles.Spindle.StartSpindle();  // Start spindle rotation with current parameters.
    }
  }

  /// <summary>
  /// Event handler for G87 back boring cycle (reverse boring with orientation).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G87BackBoringCycleEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // Skip unnecessary movements when the rapid traverse point and bottom point (hole bottom) don't match
      if (IsNotEqualPoint(DrillingCycles.Former.RapidPoint, DrillingCycles.Former.BottomPoint))
      {
        // If when returning to the rapid traverse level, the coordinates of the current point match the coordinates of the rapid traverse point
        if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel && IsEqualPoint(point, DrillingCycles.Former.RapidPoint))
          handled = true;  // Handle the movement, preventing further default handling.
      }

      // Skip unnecessary movements when the shifted rapid traverse point and bottom point (hole bottom) don't match
      if (IsNotEqualPoint(DrillingCycles.ShiftFormer.ShiftRapidPoint, DrillingCycles.ShiftFormer.ShiftBottomPoint))
      {
        // If when returning to the rapid traverse level, the coordinates of the current point match the coordinates of the shifted rapid traverse point
        if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel && IsEqualPoint(point, DrillingCycles.ShiftFormer.ShiftRapidPoint))
          handled = true;  // Handle the movement, preventing further default handling.
      }

      // Skip unnecessary movements when the shifted rapid traverse point and top point (return point) don't match
      if (IsNotEqualPoint(DrillingCycles.ShiftFormer.ShiftRapidPoint, DrillingCycles.ShiftFormer.ShiftTopPoint))
      {
        // If when returning to the top level, the coordinates of the current point match the coordinates of the shifted rapid traverse point
        if (moveType == TNCDrillingCycleMoveType.mtReturnToTopLevel && IsEqualPoint(point, DrillingCycles.ShiftFormer.ShiftRapidPoint))
          handled = true;  // Handle the movement, preventing further default handling.
      }
    }

    /// <inheritdoc />
    public override void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // If after reaching the bottom point (hole bottom), the coordinates of the current point match the coordinates of the bottom point
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel && IsEqualPoint(point, DrillingCycles.Former.BottomPoint))
        DrillingCycles.Spindle.OrientSpindle(0);  // Orient the spindle to 0 degrees.

      // If after moving to the first or next hole, the cycle repeat count is not zero
      if (moveType == TNCDrillingCycleMoveType.mtMoveToNextHole && DrillingCycles.CycleCount != 0)
        DrillingCycles.Spindle.OrientSpindle(0);  // Orient the spindle to 0 degrees.

      // If after moving to the rapid traverse level, the coordinates of the current point match the coordinates of the rapid traverse point
      if (moveType == TNCDrillingCycleMoveType.mtMoveToRapidLevel && IsEqualPoint(point, DrillingCycles.Former.RapidPoint))
        DrillingCycles.Spindle.StartSpindle();  // Start spindle rotation with current parameters.
    }
  }

  /// <summary>
  /// Event handler for G88 manual boring cycle (boring with dwell and manual retraction).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G88BoringCycleWithManualRetractEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // When returning to the rapid traverse level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel)
        handled = true; // Handle the movement, preventing further default handling.
    }

    /// <inheritdoc />
    public override void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // After returning to the return level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToTopLevel)
        DrillingCycles.Spindle.StartSpindle();  // Start spindle rotation with current parameters.

      // After reaching the bottom point (hole bottom)
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel)
      {
        DrillingCycles.Spindle.StopSpindle();                             // Stop spindle rotation.
        DrillingCycles.CLData.AddDelay(DrillingCycles.DwellTime);  // Add a dwell time.
        DrillingCycles.CLData.AddOpStop();                                // Add optional stop command.
      }
    }
  }

  /// <summary>
  /// Event handler for G89 boring cycle (boring with dwell at the bottom and return at working feed rate).
  /// </summary>
  /// <param name="drillingCyclesHelper">Instance of <see cref="DCycles.DrillingCycles"/> class that provides helper methods and cycle data.</param>
  public class G89BoringCycleWithDwellEventHandler(DrillingCycles drillingCyclesHelper) : DrillingCycleEventHandler(drillingCyclesHelper)
  {
    /// <inheritdoc />
    public override void OnMove(TNCDrillingCycleMoveType moveType, ref TNC3DPoint point, ref TNCFeedType feedType, ref bool handled)
    {
      base.OnMove(moveType, ref point, ref feedType, ref handled);

      // When returning to the rapid traverse level
      if (moveType == TNCDrillingCycleMoveType.mtReturnToRapidLevel)
        feedType = TNCFeedType.ffWorking;  // Set working feed rate.
    }

    /// <inheritdoc />
    public override void AfterMove(TNCDrillingCycleMoveType moveType, TNC3DPoint point, TNCFeedType feedType)
    {
      // After reaching the bottom point (hole bottom)
      if (moveType == TNCDrillingCycleMoveType.mtMoveToBottomLevel)
        DrillingCycles.CLData.AddDelay(DrillingCycles.DwellTime);  // Add a dwell time.
    }
  }
}
