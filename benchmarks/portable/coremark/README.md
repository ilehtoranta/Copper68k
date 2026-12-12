# CoreMark guest for Copper68k comparisons

This port runs the unmodified benchmark algorithms from [EEMBC CoreMark](https://github.com/eembc/coremark) at revision `1f483d5b8316753a742cbf5590caf5bd0a4e4777`. The local files supply the freestanding types, memory setup and result interface. The standard data size is 2,000 bytes. Both required seed sets execute in one call to `guest_main`.

`prepare.py` checks out the pinned upstream revision into an artifact directory and returns the C source paths and compiler flags. Link those sources with the common Copper68k guest startup and runtime. The local port supplies inert host timing and reporting functions because the harness calls `guest_main` directly. Link with `--gc-sections` to discard the unused upstream command-line `main`. Keep the upstream source files unmodified.

The guest reads a 32-bit big-endian iteration count at `$81000`. Zero selects five iterations. It writes twelve 32-bit big-endian words beginning at `$80000`.

| Word | Meaning |
| ---: | --- |
| 0 | Completion marker `$434D4F4B` if both seed sets pass, `$434D4641` otherwise |
| 1 | Iterations per seed set |
| 2–6 | Performance seed set, list CRC, matrix CRC, state CRC, final CRC, pass flag |
| 7–11 | Validation seed set, same fields |

The first three CRCs for the performance set must be `$E714`, `$1FD7`, `$8E3A`. For the validation set they must be `$E3C1`, `$0747`, `$8D84`. `prepare.validate(words, iterations)` checks the marker, count, both seed sets and their pass flags. The final CRC varies with iteration count and provides an additional parity check between engines.

A separate native host build of the same upstream sources and wrapper returned the following final CRCs. The validator checks both values at these counts.

| Iterations per seed | Performance | Validation |
| ---: | ---: | ---: |
| 5 | `$F24C` | `$6751` |
| 16 | `$DD50` | `$BF16` |
| 20 | `$4983` | `$AD38` |

[CoreMark's run rules](https://github.com/eembc/coremark#run-rules) require at least ten seconds of execution for an official score. Short emulator comparisons using this guest are research measurements of the same workload and should be reported with their iteration count and elapsed time.
