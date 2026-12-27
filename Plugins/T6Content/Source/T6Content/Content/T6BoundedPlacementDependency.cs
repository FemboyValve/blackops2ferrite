namespace T6.Content;

// Flat value from the SAME original catalogue observation owner and revision sequence.
// State: 0 unresolved, 1 resolved source, 2 no geometry. No source pointer or copied model string.
public readonly record struct T6BoundedPlacementDependency(long ObservedRevision, int State,
    int ZoneIndex, int IsDefault, int HasLod0Surfaces);
public readonly record struct T6BoundedPlacementDemand(int SourceIndex, T6BoundedPlacementDependency Dependency);
