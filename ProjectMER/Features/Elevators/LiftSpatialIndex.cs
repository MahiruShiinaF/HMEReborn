namespace ProjectMER.Features.Elevators;

// Indices refer to one frame's player sample. Cells and result lists are reused.
internal sealed class LiftSpatialIndex
{
    private const float CellSize = 16f;
    private readonly Dictionary<(int X,int Y,int Z),List<int>> _cells = new();
    private readonly Stack<List<int>> _pool = new();
    private static int Cell(float coordinate) => (int)Math.Floor(coordinate/CellSize);

    internal void Clear()
    {
        foreach (var list in _cells.Values)
        {
            list.Clear();
            _pool.Push(list);
        }
        _cells.Clear();
    }

    internal void Add(int index, float x, float y, float z)
    {
        var cell = (Cell(x),Cell(y),Cell(z));
        if (!_cells.TryGetValue(cell,out var list))
        {
            list = _pool.Count == 0 ? new List<int>() : _pool.Pop();
            _cells.Add(cell,list);
        }
        list.Add(index);
    }

    internal void Collect(float x, float y, float z, float radius, List<int> result)
    {
        result.Clear();
        int hiX=Cell(x+radius),hiY=Cell(y+radius),hiZ=Cell(z+radius);
        for(int cx=Cell(x-radius);cx<=hiX;cx++)
        for(int cy=Cell(y-radius);cy<=hiY;cy++)
        for(int cz=Cell(z-radius);cz<=hiZ;cz++)
            if (_cells.TryGetValue((cx,cy,cz),out var list)) result.AddRange(list);
    }
}
