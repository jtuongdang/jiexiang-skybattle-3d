using System.Collections.Generic;
using Godot;

namespace SkyBattle3D.World;

/// <summary>Reusable broad phase for point data. Results retain insertion order for deterministic ties.</summary>
internal sealed class SpatialBuckets<T>(float cellSize)
{
    private readonly List<(T Value, Vector3I Cell)> _entries = new();
    private readonly Dictionary<Vector3I, List<int>> _buckets = new();
    private readonly Stack<List<int>> _pool = new();

    internal int Count => _entries.Count;
    internal T this[int index] => _entries[index].Value;

    internal void Reset()
    {
        foreach (var bucket in _buckets.Values)
        {
            bucket.Clear();
            _pool.Push(bucket);
        }
        _buckets.Clear();
        _entries.Clear();
    }

    internal void Add(T value, Vector3 position)
    {
        Vector3I cell = Cell(position);
        GetBucket(cell).Add(_entries.Count);
        _entries.Add((value, cell));
    }

    internal void Move(int index, Vector3 position)
    {
        var previous = _entries[index];
        Vector3I cell = Cell(position);
        if (previous.Cell == cell) return;
        var old = _buckets[previous.Cell];
        old.Remove(index);
        if (old.Count == 0)
        {
            _buckets.Remove(previous.Cell);
            _pool.Push(old);
        }
        GetBucket(cell).Add(index);
        _entries[index] = (previous.Value, cell);
    }

    internal void Collect(Vector3 min, Vector3 max, List<int> found)
    {
        found.Clear();
        if (_buckets.Count == 0) return;
        Vector3I low = Cell(min), high = Cell(max);
        long volume = ((long)high.X - low.X + 1) * ((long)high.Y - low.Y + 1) * ((long)high.Z - low.Z + 1);
        if (volume <= _buckets.Count * 2L)
        {
            for (int z = low.Z; z <= high.Z; z++)
                for (int y = low.Y; y <= high.Y; y++)
                    for (int x = low.X; x <= high.X; x++)
                        if (_buckets.TryGetValue(new(x, y, z), out var bucket)) found.AddRange(bucket);
        }
        else
        {
            foreach (var (cell, bucket) in _buckets)
                if (cell.X >= low.X && cell.X <= high.X && cell.Y >= low.Y && cell.Y <= high.Y &&
                    cell.Z >= low.Z && cell.Z <= high.Z) found.AddRange(bucket);
        }
        found.Sort();
    }

    private Vector3I Cell(Vector3 position) => new(
        Mathf.FloorToInt(position.X / cellSize), Mathf.FloorToInt(position.Y / cellSize), Mathf.FloorToInt(position.Z / cellSize));

    private List<int> GetBucket(Vector3I cell)
    {
        if (!_buckets.TryGetValue(cell, out var bucket))
        {
            bucket = _pool.TryPop(out var reused) ? reused : new List<int>();
            _buckets.Add(cell, bucket);
        }
        return bucket;
    }
}
