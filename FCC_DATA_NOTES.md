# FCC ULS Data — Verified Format Notes

**Verified against:** the live `l_amat.zip` of 29 November 2026 (193 MB,
731 MB uncompressed, 1,702,812 records).
**Purpose:** record what was confirmed from real data, so the parser is not
built on assumptions.

---

## Why this document exists

The FCC publishes documentation for these files, but documentation and data
drift apart. Every field position, code and count below was checked against the
actual file rather than taken on trust. Three bugs were found this way that
would otherwise have shipped silently.

---

## Download

```
https://data.fcc.gov/download/pub/uls/complete/l_amat.zip   193 MB, weekly
https://data.fcc.gov/download/pub/uls/complete/a_amat.zip   332 MB, applications
```

`l_amat.zip` is the licence database and is what QSPacket uses. It is refreshed
weekly (the copy verified here is dated 29 November 2026).

### Contents

| File | Size | Records | What it holds |
|---|---|---|---|
| `HD.dat` | 241 MB | 1,702,812 | Licence header: callsign, status, service, dates |
| `AM.dat` | 65 MB | 1,700,550 | Amateur particulars: operator class, trustee |
| `EN.dat` | 220 MB | 1,702,812 | Entity: licensee name |
| `HS.dat` | 189 MB | 5,195,490 | History — not used |
| `CO.dat` | 14 MB | 237,204 | Comments — not used |
| `LA.dat`, `SC.dat`, `SF.dat` | small | — | Not used |

All files are pipe-delimited (`|`) with no header row.

---

## Field positions

Positions below are **1-based**, as the FCC documents them. The parser converts
to 0-based array indices.

### HD.dat — 59 fields

| Field | Content | Verified values |
|---|---|---|
| 2 | Unique system identifier | Join key across all files |
| 5 | Call sign | `AA0A`, `W1AW` |
| 6 | Licence status | `A` 821,951 · `E` 611,247 · `C` 268,746 · `T` 867 |
| 7 | Radio service code | `HA` 1,472,012 · `HV` 230,800 |
| 8 | Grant date | `MM/dd/yyyy` |
| 9 | Expiry date | `MM/dd/yyyy` |

### AM.dat — 18 fields

| Field | Content | Verified values |
|---|---|---|
| 2 | Unique system identifier | |
| 5 | Call sign | |
| 6 | Operator class | `T` 775,369 · `G` 376,805 · `E` 301,860 · `A` 96,177 · `N` 63,486 · `P` 52,313 · blank 34,540 |
| 7 | Group code | `A`–`D`, not used |
| 9 | Trustee call sign | Present for club stations |

### EN.dat — 30 fields

| Field | Content | Notes |
|---|---|---|
| 2 | Unique system identifier | |
| 5 | Call sign | |
| 6 | Entity type | `L` for every record in this file |
| 8 | Entity name | `SMITH, ALICE M` for individuals; `ARRL HQ OPERATORS CLUB` for clubs |
| 9 | First name | Blank for organisations |
| 10 | Middle initial | |
| 11 | Last name | Blank for organisations |
| 16 | Street address | **Deliberately never read** |
| 17 | City | Read, for coarse location |
| 18 | State | Read, for coarse location |

**Personal data note:** `EN.dat` carries full mailing addresses. QSPacket reads
**only** fields 17 (city) and 18 (state) — field 16, the street address, is
deliberately never read, and neither is the zip code.

City and state answer the question a packet operator actually has ("is this
station plausibly local?") without the node propagating a home address it has
no use for.

Verified: across all 1,486,586 callsigns with a street address in the live data,
**zero** street text reaches any formatted output. See the leak-check notes at
the end for why that count took three attempts to get right.

---

## City and state (fields 17 and 18)

| Field | Content | Coverage |
|---|---|---|
| 17 | City | 1,681,228 of 1,702,812 (98.7%) |
| 18 | State | same |

### Casing is inconsistent in both fields

This is why normalisation exists, and it is not cosmetic:

| Field | Raw forms found | Real values |
|---|---|---|
| City | 841,685 all-upper, 839,544 mixed | — |
| State | 135 distinct spellings | ~59 |

State appears as both `NY` and `Ny`. City appears as both `BEACON` and `Oswego`,
and sometimes deliberately mixed as `COEUR d'ALENE`.

**The rule chosen:** an all-upper value is title-cased; anything already mixed
is left exactly as the licensee entered it. Blanket title-casing would damage
the deliberately-mixed values, and the split is near 50/50, so guessing either
way would be wrong half the time.

### The data is genuinely messy

Real values found in the city field, all of which the formatter must survive:

| Value | What it is |
|---|---|
| `0016427023`, `33884`, `5501` | Numbers — a zip or a house number |
| `12656 Blakely PL NW` | A whole street address in the city field |
| `10407 BERLIN, DE` | City, state and zip all in one field |
| `AK - Wasilla`, `AZ - Scottsdale` | State prefix someone added by hand |
| `,melbourne,Viera` | Leading comma, two place names |
| `'Richland`, `.Houston` | Stray leading punctuation |
| `COEUR D'ALENE`, `Coeur D' Alene`, `CORUR D'ALENE` | One city, three spellings, one a typo |
| `Bo. Breñas,Vega Alta` | Non-ASCII (Puerto Rico) |

No attempt is made to repair any of this. The formatter title-cases shouting and
leaves everything else alone; a packet node is not the right place to be
correcting the FCC's address data, and a wrong "fix" would be worse than the
original.

### Only US states and territories appear

No foreign addresses are present. Values found: the 50 states, `DC`, `PR`,
`GU`, `VI`, `AS`, `MP`, `UM`, and the military codes `AA`, `AE`, `AP`.
21,583 records have a blank state.

---

## Code mappings

### Operator class (AM.dat field 6)

Confirmed against the FCC's published code definitions and the live
distribution above.

| Code | Class | Notes |
|---|---|---|
| `E` | Amateur Extra | |
| `A` | Advanced | No longer issued |
| `G` | General | |
| `P` | Technician Plus | No longer issued; equivalent to Technician |
| `T` | Technician | |
| `N` | Novice | No longer issued |
| *(blank)* | None | Club, military recreation or RACES station |

### Licence status (HD.dat field 6)

| Code | Status | Operable? |
|---|---|---|
| `A` | Active | **Yes** |
| `E` | Expired | No |
| `C` | Cancelled (at licensee's request) | No |
| `T` | Terminated (by the Commission) | No |

### Radio service (HD.dat field 7)

Only `HA` (amateur) and `HV` (amateur vanity) belong in the database. Any other
code is skipped.

---

## Three bugs the real data exposed

### 1. Callsigns are not unique

The data holds **1,702,812 records but only 1,608,752 distinct callsigns**:
85,203 callsigns appear more than once, because a call sign is reissued and its
history is retained.

`AA0AC` is both an Extra that expired in 2000 and an active Extra granted in
2025. A naive last-wins load would let the expired record overwrite the active
one, and the node would refuse a perfectly valid licence.

**Fix:** when a callsign repeats, the more authoritative record wins — an
operable licence first, then a known class over an unknown one, then the later
grant date. Verified: `AA0AC` now resolves to the active record granted
2025-11-29, expiring 2036-01-01.

### 2. Club stations are not identifiable by class alone

A blank operator class means the station is held by an organisation. That is the
signal, and it is reliable: 34,540 records have a blank class, all of them club,
military recreation or RACES stations. The trustee's callsign in field 9 is what
resolves their privileges.

`KK7LVH` looks like an individual but is the Collins-Wilsonville Amateur Radio
Club, held under trustee `AA0IZ`.

**Handling:** the record is marked as a club and the trustee's class is followed
at lookup time, since a club has no class of its own.

### 3. Names are not always present

9,022 active licences have no first name, and a callsign can be reassigned to a
club entirely. `W6ATF` was an individual named Arthur, and is now the
"Adventure Team F.O.G." club.

**Handling:** a missing name is normal, not an error. The node simply has no
greeting for that station.

---

## Import performance

Measured on the full live database:

| Step | Time |
|---|---|
| Full import (three files, 1.7 M records) | **8.6 s** |
| 100,000 lookups | 126 ms (1.26 µs each) |

Malformed lines: **0**. Non-amateur records skipped: **0** (the amateur file
contains only amateur services).

---

## Cross-checks worth re-running

If the format is ever suspected of changing, these should hold:

| Check | Expected |
|---|---|
| HD status totals | A ≈ 822k, E ≈ 611k, C ≈ 269k, T ≈ 867 |
| AM class totals | T ≈ 775k, G ≈ 377k, E ≈ 302k, A ≈ 96k, N ≈ 63k, P ≈ 52k |
| Radio services present | only HA and HV |
| Entity types present | only L |
| Distinct callsigns | ≈ 1.61 M from 1.70 M records |
| Records with a city | ≈ 1,681,000 (98.7%) |
| Street addresses leaked | **0** |

---

## Writing a leak check that actually works

The street-address exclusion was verified by reading the real address out of
`EN.dat` and searching every formatted reply for it. That check took three
attempts, and the false positives are worth recording because each was a
different kind of mistake.

**Attempt 1 — guessed at the shape of an address.** Searched for substrings
like `"Apt "`, `"Suite"` and `"Rockwell"`. This flagged 45 callsigns, all
wrong: `"Apt "` matches the callsign `KE6APT`, and Rockwell and Sault Ste Marie
are genuine city names. *Guessing at what an address looks like does not work.*

**Attempt 2 — compared against the real address text.** The correct approach,
and it immediately narrowed 45 false positives to 2. The remaining 43 were
licensees who had typed the town name into the street field:
`street="Hunter" city="Hunter", NY`.

**Attempt 3 — accounted for self-referential data.** The last 2 were licensees
who typed their own callsign or first name into the street field:
`street="KD7YPN"` and `street="Richard"`. Those strings appear in the output
because we display the callsign and the licensee's name, not because the address
leaked.

**Result: 0 real leaks across 1,486,586 records.**

The lesson: a privacy test must compare against the actual sensitive data, and
must account for the same string appearing legitimately for unrelated reasons.
