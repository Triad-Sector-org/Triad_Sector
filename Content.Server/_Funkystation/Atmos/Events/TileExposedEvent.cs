namespace Content.Server._Funkystation.Atmos.Events
{
    /// <summary>
    /// Funky - raised on a grid when an atmos hotspot heats a tile, so flammable puddles on it can catch fire.
    /// </summary>
    [ByRefEvent]
    public readonly record struct TileExposedEvent(Vector2i Tile, float Temperature, float Volume, EntityUid? SparkSource);
}
