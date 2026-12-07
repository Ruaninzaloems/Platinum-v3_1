namespace Platinum.Leave.Domain.Configuration;

/// <summary>A validation failure for one input field; <see cref="Field"/> is the property name of the submitted values.</summary>
public sealed record FieldError(string Field, string Message);
