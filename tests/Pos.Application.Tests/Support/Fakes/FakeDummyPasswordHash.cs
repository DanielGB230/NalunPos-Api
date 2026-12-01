namespace Pos.Application.Tests.Support.Fakes;

using Pos.Application.Common.Interfaces;
using Pos.Domain.ValueObjects;

public sealed class FakeDummyPasswordHash : IDummyPasswordHash
{
    public PasswordHash Value { get; } = new("DUMMY_HASH");
}
