using System.Reflection;

namespace Mistruna.Core.Abstractions.Events;

/// <summary>
/// Stable name of an integration event, for example <c>evently.booking-confirmed.v1</c>. It is the routing key of the
/// message, so the class can be renamed. An incompatible change of the event needs a new name.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EventNameAttribute(string name) : Attribute
{
    /// <summary>Name of the event.</summary>
    public string Name { get; } = name;

    /// <summary>Returns the name of an event class.</summary>
    /// <exception cref="InvalidOperationException">The class has no name.</exception>
    public static string Of(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        return eventType.GetCustomAttribute<EventNameAttribute>()?.Name
            ?? throw new InvalidOperationException($"{eventType.Name} must have the [EventName] attribute.");
    }
}
