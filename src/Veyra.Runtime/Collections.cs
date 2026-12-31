using System.Collections;

namespace Veyra.Runtime;

/// <summary>Non-generic view of a Veyra dictionary, used by dynamic runtime helpers and standard modules.</summary>
public interface IVeyraDictionary
{
    int Count { get; }
    IEnumerable<string> KeyNames { get; }
    object? GetObject(string key);
    void SetObject(string key, object? value);
    bool ContainsObject(string key);
}

/// <summary>Dynamic-size typed list used by Veyra's <c>T[]</c> type.</summary>
public sealed class VeyraList<T> : IEnumerable<T>, IList
{
    private readonly List<T> _items = new();

    public VeyraList() { }
    public VeyraList(IEnumerable<T> items) => _items.AddRange(items);

    public int length => _items.Count;
    public int Count => _items.Count;

    public T this[int index]
    {
        get => _items[index];
        set => _items[index] = value;
    }

    public void add(T item) => _items.Add(item);
    public void Add(T item) => _items.Add(item);
    public void insert(int index, T item) => _items.Insert(index, item);
    public bool remove(T item) => _items.Remove(item);
    public void removeAt(int index) => _items.RemoveAt(index);
    public bool contains(T item) => _items.Contains(item);
    public int indexOf(T item) => _items.IndexOf(item);
    public void clear() => _items.Clear();

    public VeyraList<TResult> map<TResult>(Func<T, TResult> selector)
    {
        var result = new VeyraList<TResult>();
        foreach (var item in _items) result.add(selector(item));
        return result;
    }

    public VeyraList<T> filter(Func<T, bool> predicate)
    {
        var result = new VeyraList<T>();
        foreach (var item in _items)
        {
            if (predicate(item)) result.add(item);
        }
        return result;
    }

    public void forEach(Action<T> action)
    {
        foreach (var item in _items) action(item);
    }

    public bool any(Func<T, bool> predicate)
    {
        foreach (var item in _items)
        {
            if (predicate(item)) return true;
        }
        return false;
    }

    public bool all(Func<T, bool> predicate)
    {
        foreach (var item in _items)
        {
            if (!predicate(item)) return false;
        }
        return true;
    }

    public T reduce(T seed, Func<T, T, T> function)
    {
        var accumulated = seed;
        foreach (var item in _items) accumulated = function(accumulated, item);
        return accumulated;
    }

    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => VeyraRuntime.FormatValue(this);

    // Non-generic IList is used by the dynamic runtime helpers when a typed list is held in a dynamic value.
    bool IList.IsFixedSize => false;
    bool IList.IsReadOnly => false;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => _items;
    object? IList.this[int index] { get => _items[index]; set => _items[index] = (T)value!; }
    int IList.Add(object? value) { _items.Add((T)value!); return _items.Count - 1; }
    void IList.Clear() => _items.Clear();
    bool IList.Contains(object? value) => value is T item && _items.Contains(item);
    int IList.IndexOf(object? value) => value is T item ? _items.IndexOf(item) : -1;
    void IList.Insert(int index, object? value) => _items.Insert(index, (T)value!);
    void IList.Remove(object? value) { if (value is T item) _items.Remove(item); }
    void IList.RemoveAt(int index) => _items.RemoveAt(index);
    void ICollection.CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
}

/// <summary>Insertion-ordered set used by Veyra's <c>set[T]</c> type.</summary>
public sealed class VeyraSet<T> : IEnumerable<T>
{
    private readonly List<T> _items = new();
    private readonly HashSet<T> _set = new();

    public int length => _items.Count;
    public int Count => _items.Count;

    public bool add(T item)
    {
        if (!_set.Add(item)) return false;
        _items.Add(item);
        return true;
    }

    public void Add(T item) => add(item);

    public bool contains(T item) => _set.Contains(item);

    public bool remove(T item)
    {
        if (!_set.Remove(item)) return false;
        _items.Remove(item);
        return true;
    }

    public void clear()
    {
        _set.Clear();
        _items.Clear();
    }

    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => VeyraRuntime.FormatValue(this);
}

/// <summary>Insertion-ordered string-keyed dictionary used by Veyra dictionary/object literals.</summary>
public sealed class VeyraDict<TValue> : IEnumerable<KeyValuePair<string, TValue>>, IVeyraDictionary
{
    private readonly List<string> _order = new();
    private readonly Dictionary<string, TValue> _values = new(StringComparer.Ordinal);

    public int length => _order.Count;
    public int Count => _order.Count;

    public TValue this[string key]
    {
        get => _values.TryGetValue(key, out var value)
            ? value
            : throw new KeyNotFoundException($"Key '{key}' was not found in the dictionary.");
        set
        {
            if (!_values.ContainsKey(key)) _order.Add(key);
            _values[key] = value;
        }
    }

    public bool contains(string key) => _values.ContainsKey(key);
    public TValue get(string key) => this[key];
    public void set(string key, TValue value) => this[key] = value;

    public bool remove(string key)
    {
        if (!_values.Remove(key)) return false;
        _order.Remove(key);
        return true;
    }

    public void clear()
    {
        _order.Clear();
        _values.Clear();
    }

    public VeyraList<string> keys() => new(_order);
    public VeyraList<TValue> values() => new(_order.Select(k => _values[k]));

    public IEnumerable<string> Keys => _order;
    public IEnumerable<TValue> Values => _order.Select(k => _values[k]);

    int IVeyraDictionary.Count => _order.Count;
    IEnumerable<string> IVeyraDictionary.KeyNames => _order;
    bool IVeyraDictionary.ContainsObject(string key) => _values.ContainsKey(key);
    object? IVeyraDictionary.GetObject(string key) => _values.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"Key '{key}' was not found in the dictionary.");
    void IVeyraDictionary.SetObject(string key, object? value) => this[key] = (TValue)value!;

    public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator()
    {
        foreach (var key in _order)
            yield return new KeyValuePair<string, TValue>(key, _values[key]);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => VeyraRuntime.FormatValue(this);
}

/// <summary>Heterogeneous list used for dynamically typed collection literals such as <c>[6, "7"]</c>.</summary>
public sealed class VeyraDynamicList : IEnumerable<object?>
{
    private readonly List<object?> _items = new();

    public VeyraDynamicList() { }
    public VeyraDynamicList(IEnumerable<object?> items) => _items.AddRange(items);

    public int length => _items.Count;
    public int Count => _items.Count;

    public object? this[int index]
    {
        get => _items[index];
        set => _items[index] = value;
    }

    public void add(object? item) => _items.Add(item);
    public void Add(object? item) => _items.Add(item);
    public void insert(int index, object? item) => _items.Insert(index, item);
    public bool remove(object? item) => _items.Remove(item);
    public void removeAt(int index) => _items.RemoveAt(index);
    public bool contains(object? item) => _items.Contains(item);
    public int indexOf(object? item) => _items.IndexOf(item);
    public void clear() => _items.Clear();

    public IEnumerator<object?> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => VeyraRuntime.FormatValue(this);
}

/// <summary>The standard Veyra error exception, mapped to the built-in <c>Error</c> type.</summary>
public class VeyraError : Exception
{
    public VeyraError(string message) : base(message) { }
    public VeyraError(string message, Exception innerException) : base(message, innerException) { }
}
