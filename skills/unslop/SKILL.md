---
name: unslop
title: Unslop UI
description: Audit and strip AI UI slop (purple gradients, glows, emoji labels, uneven spacing, shouty copy) and redesign interfaces around a real product direction.
triggers: unslop, деслоп, нейрослоп, slop, polish ui, redesign ui, редизайн, отполируй интерфейс, убери нейрослоп, clean up ui
files: *.html, *.css, *.tsx, *.jsx, *.vue, *.svelte, *.axaml
mode: suggest
---

# Unslop

Adapted for Keyless Harness from **unslop** by Damir Sokolovsky ([@heydamir](https://x.com/heydamir), [github.com/heydamir/unslop](https://github.com/heydamir/unslop)), licensed under CC BY 4.0.

Vibecoded UI fails in the same predictable ways. Every surface glows, every label has an emoji, spacing is whatever the model typed that day, and the copy shouts. Unslopping fixes the craft and keeps the product. The features, content and order of sections stay. What changes is that every size, color, word and image becomes deliberate.

Removing slop is only half the job. A screen that is clean but could belong to any product is the next template. Every run ends with a screen that only this product could have.

The difference between slop and craft is where the richness goes. Slop spreads color and effects over the chrome, the backgrounds, buttons, borders and labels. Craft keeps the chrome quiet and puts the richness into one or two moments of content that people remember, like a rendered object, a crisp chart or a domain-specific view.

Work like a designer doing a redline pass, one layer at a time, across the whole screen.

Load companion references from this skill folder via `use_skill` (`name: "unslop"`, `file: "references/<file>.md"`):
- `references/signs.md` — full AI-slop sign checklist and exact fixes
- `references/tokens.md` — starting 4px spacing scale, neutral ramps, type & motion tokens
- `references/visuals.md` — choosing real product visuals and avoiding filler
- `references/effects.md` — optional canvas/glyph treatments
- `references/cjk.md`, `references/rtl.md` — CJK / RTL rules when applicable

## What good looks like

- **One bright element.** Each screen has one polished thing that carries the color and the craft. Everything around it is quiet, so it reads instantly.
- **Quiet chrome.** Navigation, buttons and text use tinted neutrals and one accent. Nothing glows, nothing competes with the primary focus.
- **A clear idea.** You can say in one sentence what the screen shows and why it belongs to this product.
- **Text on calm space.** Headlines sit in clean empty space, short and specific, with one primary and at most one secondary action.
- **Real product, real material.** Previews look like the real app with plausible data.

## Run it

1. **Look at the screen.** Read the files that render it. If a headless browser or desktop screenshot is available (`run_command` / `win_screenshot` / `agent_desktop`), capture and inspect what users actually see before editing. Use `show_html` for quick standalone HTML previews.
2. **Audit.** Read `references/signs.md` (`use_skill`) and list every sign of slop with where it lives. Check `references/rtl.md` or `references/cjk.md` if the screen uses those scripts.
3. **Decide how much to change.**
   - **Heavy slop:** run the full 9-pass process below.
   - **Light slop (polish mode):** keep the existing brand, palette, layout and direction; fix only the signs found in the audit.
   - **No slop:** say so plainly, suggest 2–3 exact small refinements, and stop unless asked.
4. **Set the 5-line direction and confirm** (`ask_user` or `send_message`) before large edits unless the user already told you to proceed immediately.
5. **Fix in nine passes, in order:**
   1. Spacing (4px grid, alignment, grouping, sidebar density)
   2. Color (one neutral ramp, 3 text roles, 1 rare accent, hairline borders, no hue gradients/glows)
   3. Icons (one line-icon set, uniform size/stroke, zero emojis in UI chrome)
   4. Copy (plain words, no hype/exclamation marks/fake stats, sentence case)
   5. Type (1–2 deliberate fonts, 400–500 weights, `tabular-nums`, no uppercase tracked tags, no italic emphasis)
   6. Layout (real app shell proportions or asymmetric hero, clear visual anchor)
   7. Details (nested radii, quiet meta instead of glowing pills, focused active states)
   8. Visuals (strip decorative blobs/orbs; show real product states/charts)
   9. Motion (remove idle pulse/ping/shimmer loops and `transition-all`; keep fast purposeful transitions)
6. **Verify & report.** Re-read the Checklist below, take a fresh screenshot after editing, compare against the audit list, and report the direction and key changes per pass.

## Direction (5 lines before editing)

- **Product.** What it does and for whom, in one plain sentence.
- **Character.** 2–3 concrete words (never vague filler like clean, modern, sleek, minimal, premium).
- **World.** The place or material the product naturally belongs to.
- **Moments.** 1–2 places where the screen gets rich color, material, or craft.
- **Signature.** One small detail only this product would have, used consistently.

## Do not

- Do not rename the product or invent fake features, metrics, or claims.
- Do not replace removed decoration with new decoration (glass, noise, neon, bento grids).
- Do not leave emojis, glowing pills, or gradient headings in UI chrome.
- Always test contrast (at least 4.5:1 for text and accent buttons) on both dark and light variants.

## Checklist

- [ ] 5-line direction written and followed
- [ ] All spacing on 4px grid; columns aligned
- [ ] One neutral ramp, 3 text roles, 1 accent with >=4.5:1 contrast
- [ ] Zero hue gradients, gradient text, glows, colored shadows, or decorative blobs
- [ ] Zero emoji in UI chrome; uniform line icon set
- [ ] Sentence case everywhere; no uppercase tracked eyebrows or trailing periods on short labels
- [ ] Nested radii; quiet active states; no idle looping pulse/shimmer animations
- [ ] Template check: swapping the product name still wouldn't fit another product
