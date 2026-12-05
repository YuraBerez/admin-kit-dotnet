namespace AdminKit;

/// <summary>
/// A geographic point as a pair of numbers, for a computed entity field over a spatial type of the
/// host (AdminKit references no spatial library). The list shows it as <c>lat, lng</c> with six
/// decimals.
/// </summary>
/// <param name="Lat">The latitude, -90 to 90.</param>
/// <param name="Lng">The longitude, -180 to 180.</param>
public readonly record struct AdminLatLng(double Lat, double Lng);
