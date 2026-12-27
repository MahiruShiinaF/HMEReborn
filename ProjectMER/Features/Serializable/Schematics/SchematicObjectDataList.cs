namespace ProjectMER.Features.Serializable.Schematics;

public class SchematicObjectDataList
{
	public string Path;

	internal bool CacheHit;

	public int RootObjectId { get; set; }

	public List<SchematicBlockData> Blocks { get; set; } = new();
}
