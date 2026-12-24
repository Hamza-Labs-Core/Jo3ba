using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>An object the windows show, which follows the interface language (<see cref="ShownText"/>).</summary>
public interface IShownText : INotifyPropertyChanged
{
    /// <summary>Tells the windows, and nobody else, that <paramref name="property"/> reads differently now.</summary>
    void TellWindows(PropertyChangedEventArgs property);
}

/// <summary>
/// Makes what is on the screen follow the interface language. Every object a window shows derives from
/// <see cref="ShownObject"/> or <see cref="ShownRecord"/>, which list themselves here. After a change
/// of language their stored texts are made again from the key they were made with (<see cref="Loc.Again"/>), and then
/// each tells the bindings that show it to read again. Lists keep their rows, so selections and scroll positions
/// stay, and no property is set, so nothing is saved.
/// </summary>
internal static class ShownText
{
    private static readonly ConditionalWeakTable<object, object?> Shown = new();
    private static readonly ConditionalWeakTable<object, Action> Followers = new();
    private static readonly ConcurrentDictionary<Type, Texts> TypesTexts = new();
    private static readonly ConcurrentDictionary<FieldInfo, Action<object, string, string>> Swaps = new();
    private static readonly MethodInfo CompareExchange = typeof(Interlocked).GetMethods()
        .Single(method => method is { Name: nameof(Interlocked.CompareExchange), IsGenericMethod: true }).MakeGenericMethod(typeof(string));

    /// <summary>What of a type follows the language: the fields that store text, and the properties a binding reads.</summary>
    private sealed record Texts(FieldInfo[] Fields, PropertyChangedEventArgs[] Properties);

    /// <summary>Remembers, for as long as it lives, that <paramref name="item"/> follows the language.</summary>
    public static void Add(IShownText item) => Shown.AddOrUpdate(item, null);

    /// <summary>
    /// Runs <paramref name="writeTexts"/> now and after every change of language, for as long as
    /// <paramref name="owner"/> lives: for a control whose texts are set in code instead of bound.
    /// </summary>
    public static void Follow(object owner, Action writeTexts)
    {
        writeTexts();
        Followers.AddOrUpdate(owner, writeTexts);
    }

    /// <summary>Puts everything the windows show into the language of now.</summary>
    public static void Refresh()
    {
        var items = Shown.Select(pair => (IShownText)pair.Key).ToList();
        // All texts first: a property of one object can read the text of another
        foreach (var item in items)
        {
            foreach (var field in TextsOf(item).Fields)
            {
                if (field.GetValue(item) is string text && Loc.Again(text) is { } again && !ReferenceEquals(text, again))
                    Swaps.GetOrAdd(field, SwapOf)(item, again, text);
            }
        }

        foreach (var item in items)
        {
            foreach (var property in TextsOf(item).Properties)
                item.TellWindows(property);
        }

        foreach (var follower in Followers.Select(pair => pair.Value).ToList())
            follower();
    }

    /// <summary>
    /// Writes a field only while it still holds the text that was read: a download or a check can set it on its own
    /// thread at that moment, and what it wrote is newer.
    /// </summary>
    private static Action<object, string, string> SwapOf(FieldInfo field)
    {
        var method = new DynamicMethod("Swap", null, [typeof(object), typeof(string), typeof(string)], typeof(ShownText), skipVisibility: true);
        var code = method.GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Castclass, field.DeclaringType!);
        code.Emit(OpCodes.Ldflda, field);
        code.Emit(OpCodes.Ldarg_1);
        code.Emit(OpCodes.Ldarg_2);
        code.Emit(OpCodes.Call, CompareExchange);
        code.Emit(OpCodes.Pop);
        code.Emit(OpCodes.Ret);
        return method.CreateDelegate<Action<object, string, string>>();
    }

    private static Texts TextsOf(object item) => TypesTexts.GetOrAdd(item.GetType(), static type =>
    {
        var fields = new List<FieldInfo>();
        for (var level = type; level != null && level != typeof(object); level = level.BaseType)
        {
            fields.AddRange(level.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(field => field.FieldType == typeof(string)));
        }

        // Texts, numbers, dates and choices. A list is left alone: a new list would clear the selection of its
        // control, and its rows follow the language themselves
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)
            .Where(property => property.GetIndexParameters().Length == 0
                               && (property.PropertyType == typeof(string) || property.PropertyType.IsValueType))
            .Select(property => property.Name).Append(nameof(ShownRecord.Words)).Distinct()
            .Select(name => new PropertyChangedEventArgs(name));
        return new Texts([.. fields], [.. properties]);
    });
}
