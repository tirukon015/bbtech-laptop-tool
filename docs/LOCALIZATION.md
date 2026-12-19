# Languages (2.4.0)

English is the default. New screens write their text through `L.T("English text")` (`BBTech.Core.Localization`).
The English text is the key and the fallback.

To add a language: put `lang\<code>.json` (UTF-8) beside the program, an object of `"English text": "translation"`.
A missing entry stays in English, so a partly translated file is safe. `{0}`, `{1}` may be moved by the translator.

Dates are written `2026-12-15 14:05` (24-hour), numbers with a point, units after a no-break space (`46 °C`),
whatever the Windows region is.

State in 2.4.0: Home, the TEST choices and the status line use `L.T`. Older screens and the Hub still hold their
English text in code; moving them is mechanical work for a later version. No language is selectable yet.
