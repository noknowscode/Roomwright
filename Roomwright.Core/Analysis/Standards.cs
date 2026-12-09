namespace Roomwright.Core.Analysis;

/// <summary>
/// The thresholds every check uses, in metres. Rules of thumb drawn from published standards and rounded
/// (ADA 2010, NKBA, the UK Nationally Described Space Standard, Blondel's stair rule): a study aid,
/// never a code review. The spec's Standards table names each source.
/// </summary>
public static class Standards
{
    /// <summary>Analysis grid resolution.</summary>
    public const double Cell = 0.05;

    /// <summary>Anything lower is stepped over (rugs, mats).</summary>
    public const double ObstructionHeight = 0.05;

    public const double WalkWidth = 0.6;
    public const double AccessWidth = 0.9;
    public const double DoorAccessWidth = 0.8;
    public const double TurningDiameter = 1.5;

    /// <summary>A door's clear width: its nominal width less the stops and the open leaf.</summary>
    public const double DoorFrameLoss = 0.05;

    /// <summary>Narrowest gap a person still squeezes through sideways: floor beyond it counts as dead space.</summary>
    public const double SqueezeWidth = 0.4;

    public const double StairMinWidth = 0.86;
    public const double RiserMin = 0.15;
    public const double RiserMax = 0.19;
    public const double GoingMin = 0.25;
    public const double GoingMax = 0.30;
    public const double PaceMin = 0.60;
    public const double PaceMax = 0.65;

    /// <summary>Clear landing depth in front of the bottom step.</summary>
    public const double StairLanding = 0.9;

    public const double SingleBedroomArea = 7.5;
    public const double SingleBedroomWidth = 2.15;
    public const double DoubleBedroomArea = 11.5;
    public const double DoubleBedroomWidth = 2.75;
    public const double MinCeiling = 2.3;

    /// <summary>A bed this wide or wider sleeps two.</summary>
    public const double DoubleBedWidth = 1.2;

    /// <summary>Seat width on a sofa.</summary>
    public const double SeatWidth = 0.6;

    /// <summary>A clearance short by less than this is not reported.</summary>
    public const double Tolerance = 0.02;

    /// <summary>A clearance below this share of what it needs is a failure; above it, a warning.</summary>
    public const double FailShare = 0.75;

    public const string Note = "Checks use simplified rules of thumb from ADA 2010, NKBA guidelines and the UK space standard. They are a study aid, not a code review.";
}
