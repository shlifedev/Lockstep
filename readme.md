# Summary

Deterministic + Lockstep Framework.

> Supporting just **Unity 7** lets the package ship as plain C# 14 source: easy to read and debug, no DLL rebuilds, and build-time math rewrite works directly on your asmdefs.



## Achieving Determinism with Double

This is part of a synchronization engine I use in a personal project.

With C#'s `Math` library, results can differ in the last bit depending on the device or runtime.

Basic arithmetic operators and `Sqrt`, however, have their rounding defined by `IEEE 754`, so the same input should produce the same bits.

This library therefore provides determinism by replacing only the math functions.


## Features

**Math**
- `Sin`, `Cos`, `Atan2`, `Exp`, `Log`, `Pow`, `Lerp` for `double` and `float`
- No fixed-point types. Keep using `double`.

**Lockstep**
- Only inputs are sent, not game state
- The host collects inputs into ticks and doesn't wait for slow players
- Desync detection with checksums
- Rejoin and replay from the input log
- TCP transport, plus an in-memory link and lag simulator for testing

**Tools** (convenience)
- Analyzer: compile errors for `Math.Sin`, `UnityEngine.Random`, `DateTime.Now` and more in rule assemblies
- Code fix: replace `Math` calls with `StableMath` from your IDE
- Build rewrite: keep writing `Math`, it becomes `StableMath` at build time
- `DTSin`, `DTCos`, `DTPow`, `DTLerp` extensions and a seeded `Pcg32` random
- `StateLog` to find which value caused a desync
- `DeterminismProbe`, `DeterminismVersion`, `DeterminismTrace`

**Not included**
- Rollback, input prediction, host migration, NAT traversal, physics




## Install

Unity 7000.0 or later. Add this to `Packages/manifest.json`:

```json
"com.shlifedev.deterministic-lockstep": "https://github.com/shlifedev/DeterministicLockstep.git"
```

## Analyzer

Reference `DeterministicLockstep.Determinism` from your rules asmdef and add one line to that assembly. Other assemblies are not checked.

```csharp
using DeterministicLockstep.Determinism;

[assembly: Deterministic]
```

The code fix runs in plain .NET projects that import `Deterministic.targets`.

## Build Rewrite

Optional. Put `UnityProject.Build.targets` in your project root and change `Game.Rules` to your rules assembly.

```xml
<Project>
  <PropertyGroup Condition="'$(AssemblyName)' == 'Game.Rules'">
    <DeterministicRewriteMath>true</DeterministicRewriteMath>
  </PropertyGroup>
  <Import Project="$(SolutionDir)Library/PackageCache/com.shlifedev.deterministic-lockstep@*/Tools~/Determinism/Deterministic.targets"
          Condition="'$(AssemblyName)' == 'Game.Rules'" />
</Project>
```

`Math`, `MathF` and `Mathf` calls to `Sin`, `Cos`, `Atan2`, `Pow`, `Exp` and `Log` are replaced. Your source files are not modified.

## Code Sample

Use `double`, but call `StableMath` instead of `Math` for functions like `Sin`, `Cos`, `Pow` and `Atan2`.

### Math

```csharp
x += StableMath.Cos(angle) * speed;
y += StableMath.Sin(angle) * speed;
```

### Your game

```csharp
public readonly struct MoveInput
{
    public readonly double Angle;
    public MoveInput(double angle) => Angle = angle;
}

public sealed class MoveSerializer : IInputSerializer<MoveInput>
{
    public void Write(BinaryWriter writer, in MoveInput input) => writer.Write(input.Angle);
    public MoveInput Read(BinaryReader reader) => new(reader.ReadDouble());
}

public sealed class MoveGame : ILockstepGame<MoveInput>
{
    private double _x, _y;

    public int Tick { get; private set; }

    public void Apply(int seat, in MoveInput input)
    {
        _x += StableMath.Cos(input.Angle);
        _y += StableMath.Sin(input.Angle);
    }

    public void Leave(int seat) { }
    public void Return(int seat) { }
    public void Step() => Tick++;

    public ulong GetChecksum() =>
        (ulong)BitConverter.DoubleToInt64Bits(_x) * 31 + (ulong)BitConverter.DoubleToInt64Bits(_y);
}
```

### Host

```csharp
var options = new RoomOptions(version: 1, answer: plan => Array.Empty<byte>());
var room = new HostRoom(options, new TcpLinkListener(IPAddress.Any, 7777), card: Array.Empty<byte>());

RelaySession<MoveInput> session = null;
room.Started += start => session = room.Attach(start, new MoveGame(), new MoveSerializer());

// when everyone is in the room
room.Call(plan: Array.Empty<byte>(), createStart: answers => Array.Empty<byte>());
```

### Loop

```csharp
room.Poll();
if (session == null) return;

session.Send(new MoveInput(angle));

elapsed += deltaTime * session.Pace;
while (elapsed >= 1.0 / 60)
{
    if (!session.TryStep())
    {
        elapsed = 1.0 / 60;
        break;
    }

    elapsed -= 1.0 / 60;
}
```
