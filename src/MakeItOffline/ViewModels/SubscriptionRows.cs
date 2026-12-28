using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Changes the rows of Subscriptions without making all of them anew. They are read again after every finished download
/// and check; making the rows of 100 subscriptions, each with its menu, stops the window for more than a second.
/// </summary>
internal static class SubscriptionRows
{
    /// <summary>
    /// What each row held when it was read. An edit can change a row without telling the window, so whether the window
    /// shows the values just read cannot be told from the row itself.
    /// </summary>
    private static readonly ConditionalWeakTable<object, object?[]> AsRead = new();

    /// <summary>
    /// The rows just read, with the row shown now in place of each one that is the same, so that it stays on screen.
    /// </summary>
    public static List<T> KeepUnchanged<T>(IEnumerable<T> shown, IEnumerable<T> read, Func<T, int> id) where T : class
    {
        var before = shown.ToDictionary(id);
        return read.Select(row =>
        {
            var values = ValuesOf(row);
            if (before.TryGetValue(id(row), out var old) && AsRead.TryGetValue(old, out var known) &&
                AreEqual(known, values) && AreEqual(ValuesOf(old), values))
                return old;
            AsRead.AddOrUpdate(row, values);
            return row;
        }).ToList();
    }

    /// <summary>Makes <paramref name="shown"/> hold <paramref name="wanted"/>, touching only the places that differ.</summary>
    public static void Show<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted) where T : class
    {
        var keep = wanted.ToHashSet<T>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i >= shown.Count)
            {
                shown.Add(wanted[i]);
                continue;
            }

            if (ReferenceEquals(shown[i], wanted[i]))
                continue;
            var at = shown.IndexOf(wanted[i]);
            if (at > i)
                shown.Move(at, i);
            else if (keep.Contains(shown[i]))
                shown.Insert(i, wanted[i]);
            else
                shown[i] = wanted[i];
        }

        while (shown.Count > wanted.Count)
            shown.RemoveAt(shown.Count - 1);
    }

    private static object?[] ValuesOf<T>(T row) where T : class => Values<T>.Properties.Select(p => p.GetValue(row)).ToArray();

    private static bool AreEqual(object?[] a, object?[] b) => a.Zip(b).All(pair => AreEqual(pair.First, pair.Second));

    /// <summary>Everything a channel or playlist holds. The tick belongs to the window.</summary>
    private static class Values<T>
    {
        public static readonly PropertyInfo[] Properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.Name != nameof(Channel.IsCheckedForRun) &&
                (p.CanWrite || p.Name == nameof(Channel.HasLocalPicture))).ToArray();
    }

    private static bool AreEqual(object? a, object? b) => (a, b) switch
    {
        (DownloadProfile x, DownloadProfile y) => x.Id == y.Id && x.Name == y.Name,
        (Channel x, Channel y) => x.Id == y.Id && x.DisplayName == y.DisplayName,
        (string x, string y) => x == y,
        // Lists of videos are not read for the rows
        (ICollection x, ICollection y) => x.Count == 0 && y.Count == 0,
        _ => Equals(a, b)
    };
}
