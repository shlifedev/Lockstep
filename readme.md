# Summary

Deterministic + Lockstep Framework.

## Achieving Determinism with Double

This is part of a synchronization engine I use in a personal project.

With C#'s `Math` library, results can differ in the last bit depending on the device or runtime.

Basic arithmetic operators and `Sqrt`, however, have their rounding defined by `IEEE 754`, so the same input should produce the same bits.

This library therefore provides determinism by replacing only the math functions.


## Features
