Tested starting values per truck, shipped with the app. Only values that differ from the general defaults.
Used when a truck has no profile yet, and by "Reset truck profile". File name = truck name from the game (e.g. khan_39_marshall.json).
Keys as in the profiles: vIdle, vMax, maxRpm, idleRpm, lowFade, hiFrom, hiTo, baseLow, baseHigh, baseHeavy (unset = baseLow), pitchStr, heavyVol, loadGain, smooth, useHigh, engineAfterCranking, startDelay (s, only with engineAfterCranking; unset = the game's own).
"repairs": repair recipes per loop, made by the offline recipe tool; numbers only, applied while loading if the loop's CRC matches.
idleRpm and maxRpm usually aren't needed: DialTable.cs has them for trucks with a tachometer, and the general defaults are moved onto that scale.
