namespace MyCat.CatAssets;

public sealed record CatFrame(string Key, TimeSpan Duration, int? GroundY = null, double Scale = 1);

