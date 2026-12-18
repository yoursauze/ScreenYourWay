namespace SceneEngine.LiveScenes;

public enum JungleIncidentKind { None, Spark, Beetle, Dew }

public readonly record struct JungleIncident(JungleIncidentKind Kind, float Progress, int Variant = 0);
