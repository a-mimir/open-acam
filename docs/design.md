# OpenACam design

One look for the phone app and the PC app: soft violet on deep, purple-tinted surfaces. Both follow the system light/dark setting; dark is the reference (the video stands out on it).

| Where | Tokens |
|---|---|
| Android | `res/values/colors.xml` (light), `res/values-night/colors.xml` (dark), mapped to Material 3 roles in `res/values/themes.xml` |
| PC | `ThemeDictionaries` in `pc/src/OpenAcam.App/App.axaml` (`Oa*` brushes plus the Fluent palettes), components in `Styles/OpenAcam.axaml` |

Change a token in both places.

## Color

| Token | Dark | Light | Use |
|---|---|---|---|
| Background | `#13111C` | `#F6F4FB` | Window and screen |
| Surface | `#1C1928` | `#FFFFFF` | Cards |
| Card stroke | `#2F2A45` | `#E4DEF2` | Card borders, dividers |
| Control | `#252136` | `#EFEBF8` | Inputs, secondary buttons, meter track |
| Outline | `#383250` | `#DCD5EC` | Control borders |
| Selected | `#2E2550` | `#E9E2FF` | Selected tab, chips |
| On selected | `#DCD2FF` | `#2B1B69` | Text on Selected |
| Text | `#EEEBF7` | `#1D1930` | Body text |
| Muted text | `#A7A1BD` | `#5F5878` | Labels, hints |
| Primary | `#A78BFA` | `#6A4CD6` | Links, icons, focus, sliders |
| Connected | `#5DD6A8` | `#1F9D72` | Connected state |
| Live | `#FF7A93` | `#D8395B` | Streaming ("LIVE") |

All text pairs meet WCAG AA (4.5:1) on their surfaces.

**Accent gradient**: 135°, `#8B6CF6` → `#C084FC`, the same in both themes, with `#170D2E` text on it. It is used only for accents: the brand mark, the primary button, switches that are on, the audio level meter and the 3 px line on top of the status card. Never as a background wash.

The video area is always dark (`#0C0B11`), in both themes.

## Type

System sans on the phone, Inter on the PC.

| Style | Size | Weight |
|---|---|---|
| Display | 26 (PC), 24 (phone) | Bold |
| Title | 20 | Bold |
| Section | 16 | Semibold |
| Body | 14 (PC), 16 (phone) | Regular |
| Label | 12 (PC), 13 (phone) | Semibold, muted |
| PIN | 20 (PC input), 40 (phone) | Bold monospace, wide spacing |

## Shape and spacing

- Corner radius: controls 10, cards 16 (20 on the phone), chips fully rounded.
- Spacing steps: 4, 8, 12, 16, 20, 24, 32.
- Controls are 40 px tall on the PC (44 for primary actions), 52 dp on the phone; touch rows 56–64 dp.

## Components

- **Primary button**: accent gradient, dark text. One per screen: Connect, Pair, Start server.
- **Secondary button**: Control background with Outline border (Disconnect, Stop).
- **Text button**: Primary color, no background (Forget this phone, Reset controls).
- **Status card**: a card with the 3 px gradient line on top, a state chip, a title and one line of detail.
- **Chips**: Selected (waiting), Connected, Live; on the video, a translucent dark chip.
- **Segmented tabs** (PC sidebar): Video, Camera, Audio, App.
- **Brand mark**: the lens (a ring around a solid pupil with a small highlight cut out of it, never touching the ring) on the gradient, in a rounded square. App icons: `android/app/src/main/res/drawable/ic_launcher_*.xml` and `pc/src/OpenAcam.App/Assets/openacam.ico`.
