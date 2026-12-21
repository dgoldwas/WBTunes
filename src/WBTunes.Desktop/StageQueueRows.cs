using System.Collections;
using WBTunes.Core;

namespace WBTunes.Desktop;

// WPF uses IList for indexed access. An enumerable alone would be copied in full.
// Cache by position so two plays of the same track have independent selection and metadata.
internal sealed class StageQueueRows(IReadOnlyList<QueueEntry> queue) : IReadOnlyList<StageQueueEntry>, IList
{
    readonly Dictionary<int, StageQueueEntry> rows = new();
    public int Count => queue.Count;
    public StageQueueEntry this[int index]
    {
        get
        {
            if (!rows.TryGetValue(index, out var row))
                rows.Add(index, row = new StageQueueEntry(index, queue[index].TrackId));
            return row;
        }
    }

    public int IndexOf(object? value) =>
        value is StageQueueEntry row && rows.TryGetValue(row.Index, out var found) && ReferenceEquals(found, row)
            ? row.Index : -1;

    public bool Contains(object? value) => IndexOf(value) >= 0;
    public IEnumerator<StageQueueEntry> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public void CopyTo(Array array, int index)
    {
        foreach (var row in this) array.SetValue(row, index++);
    }

    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    bool IList.IsFixedSize => true;
    bool IList.IsReadOnly => true;
    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}
