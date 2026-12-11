namespace Gateway.Core.Corrections;

public sealed class IdempotencyConflictException() : Exception(
    "The idempotency key was already used with a different request body.");

public sealed class IdempotencyInProgressException() : Exception(
    "A request with this idempotency key is already in progress.");