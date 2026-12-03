namespace Sysacta.Core;

/// <summary>
/// A refusal whose <see cref="Exception.Message"/> is fixed text written by Sysacta for the local user (S3-006). Only
/// this type's message may be shown in the console; every other exception (including <see cref="ArgumentException"/>
/// and <see cref="InvalidOperationException"/> from the BCL, SQLite or Windows) is replaced with fixed text.
/// The message must be a constant or built only from constants and Sysacta's own numbers: never input values, SQL,
/// tokens, paths, raw device data or another exception's text. There is deliberately no inner-exception constructor,
/// so a foreign exception cannot be re-thrown with its text exposed.
/// </summary>
public sealed class UserFacingException(string message) : Exception(message);
