namespace NordicEvents.Web.Services;

// Equal Earth projection, matching the design team's map in the original Box Tracker.
public static class BoxMap
{
    public static (double X, double Y) Project(double latitude, double longitude)
    {
        const double a = 1.340264, b = -.081106, c = .000893, d = .003796, scale = 184.73;
        var m = Math.Sqrt(3) / 2;
        var radians = Math.PI / 180;
        var lambda = (longitude + 169 + 360) % 360 - 180;
        var theta = Math.Asin(m * Math.Sin(latitude * radians));
        var t2 = theta * theta;
        var t6 = t2 * t2 * t2;
        var x = lambda * radians * Math.Cos(theta) / (m * (a + 3 * b * t2 + t6 * (7 * c + 9 * d * t2)));
        var y = theta * (a + b * t2 + t6 * (c + d * t2));
        return (500 + scale * x, 243.4 - scale * y);
    }

    public static (double X, double Y) Europe(double latitude, double longitude)
    {
        const double radians = Math.PI / 180;
        var centre = 53 * radians;
        var lat = latitude * radians;
        var lng = (longitude - 9) * radians;
        var scale = Math.Sqrt(2 / (1 + Math.Sin(centre) * Math.Sin(lat) + Math.Cos(centre) * Math.Cos(lat) * Math.Cos(lng)));
        return (324.63 + 613.98 * scale * Math.Cos(lat) * Math.Sin(lng),
            235.23 - 613.98 * scale * (Math.Cos(centre) * Math.Sin(lat) - Math.Sin(centre) * Math.Cos(lat) * Math.Cos(lng)));
    }
}
