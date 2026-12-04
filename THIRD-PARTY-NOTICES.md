# Third-party notices and credits

This mod is MIT licensed (see [LICENSE](LICENSE)). It contains, uses or learned from the work below.

## Code in this repository

| What | Where | License |
|---|---|---|
| Chipmunk2D 7 physics (modified, see `TABMP-CHANGES.md`) | `native/chipmunk/` | MIT, Copyright (c) 2007-2013 Scott Lembcke and Howling Moon Software ([LICENSE.txt](native/chipmunk/LICENSE.txt)) |
| musl libc single-precision math functions | `native/mathf/` | MIT, Copyright (c) 2005-2020 Rich Felker, et al. ([COPYRIGHT](native/mathf/COPYRIGHT)) |

## Used, not included

- **[TABModLoader](https://codeberg.org/JKstring/TABModLoader)** by JKstring loads this mod into the game. Players
  install it separately; nothing of it is in this repository or in our releases.
- **[Harmony](https://github.com/pardeike/Harmony)** by Andreas Pardeike (MIT) patches the game at runtime. The mod
  uses the copy that comes with TABModLoader.
- **They Are Billions** by Numantian Games. This is an unofficial fan mod; it contains none of the game's code or
  files.

## Ideas from other projects

- **[TABMP](https://github.com/Tanaille/TABMultiplayer)** by Tanaille, an independent multiplayer mod for the same
  game (MIT). In December 2026 we compared our approaches with theirs and took over ideas, for example the
  frame-dependent enhancer cache as a desync source and the adaptive input delay counting stalls. Where code from it
  is adapted, the source file says so in a comment, and the license below applies to that code:

```
MIT License

Copyright (c) 2026 Tanaille

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
