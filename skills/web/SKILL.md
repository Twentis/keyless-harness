---
name: web
title: Web pages
icon: 🌐
description: Build a beautiful, responsive web page, landing page or interactive 3D scene with HTML, CSS, JavaScript and Three.js
triggers: сайт, лендинг, веб-страниц, веб страниц, страничк, сверста, верстк, html, css, three.js, threejs, webgl, 3d-сцен, 3d сцен, фронтенд, landing page, landing, website, web page, webpage, frontend, front-end
files: *.html, *.htm, *.css, *.scss
---

# Beautiful web pages: HTML, CSS, JavaScript, Three.js

Goal: a page that looks designed, works on a phone and a desktop, is accessible, and opens without errors.

## 1. Before you write
1. If the project already has pages, styles or a framework (React, Vue, Svelte, Tailwind…), follow them exactly: same colors, fonts, components, file layout. Do not add a second style system.
2. For a new page with no build setup, write plain files: `index.html`, `style.css`, `main.js` (one HTML file for a small demo). No React, Tailwind or bundler unless the user asks.
3. Decide the look in one sentence before coding ("dark, calm, one violet accent, big headings") and the sections in a short list. Ask only when the user gave no hint about subject or mood.
4. Start from the templates that come with this skill (read them with use_skill and the file parameter): `template_page.html` for a normal page, `template_three.html` for a 3D scene.

## 2. HTML
- Real elements: `header`, `nav`, `main`, `section`, `footer`, `button` for actions, `a` for links. One `h1`, headings in order.
- Always `<meta name="viewport" content="width=device-width, initial-scale=1">`, a `title`, `lang`, a meta description.
- Every image: `alt`, `width`, `height`, `loading="lazy"` below the fold. Every input: a `label`.
- Real text for the subject, never "Lorem ipsum".

## 3. CSS: what makes it look good
- **Variables first**: colors, radius, spacing and fonts in `:root` custom properties. One background, one surface, one text color, one muted text color, one accent.
- **Few colors**: the accent is rare — the main button, links, one highlight. Text contrast at least 4.5:1.
- **Type**: one font family (two at most), fluid sizes with `clamp()` (`font-size: clamp(2.2rem, 6vw, 4.5rem)`), line height 1.5–1.7 for text and 1.05–1.2 for big headings, lines no wider than about `65ch`.
- **Space**: a spacing scale (4, 8, 12, 16, 24, 32, 48, 64, 96 px), generous padding between sections. Empty space is what makes a page look expensive.
- **Layout**: grid and flexbox, never fixed pixel widths; `repeat(auto-fit, minmax(260px, 1fr))` for cards; content limited with `max-width` and centered.
- **Depth**: soft, large, low-opacity shadows; 1px borders slightly lighter than the background; one radius everywhere.
- **Motion**: 150–300 ms transitions on `transform` and `opacity` only; every button and link has `:hover`, `:active` and a visible `:focus-visible`; larger animation inside `@media (prefers-reduced-motion: no-preference)`.
- **Responsive**: design for 360 px first, then widen; check 360, 768 and 1280 px; nothing scrolls sideways.
- Light and dark with `prefers-color-scheme` when cheap, by changing only the variables.

## 4. JavaScript
- Modern JS in `<script type="module">`; `addEventListener`, no inline handlers, no jQuery.
- The page is readable before and without JS; JS adds behavior.
- `IntersectionObserver` for reveal on scroll; CSS classes or `requestAnimationFrame` for animation, never `setInterval`.
- Never put user or network text into `innerHTML`; use `textContent`.

## 5. Three.js
- Load it as an ES module with an import map and a pinned version (see `template_three.html`), or `npm install three` in a project with npm.
- Always: `renderer.setPixelRatio(Math.min(devicePixelRatio, 2))`, a resize handler (camera aspect + renderer size), `renderer.setAnimationLoop(...)`, `renderer.outputColorSpace = THREE.SRGBColorSpace` with textures.
- Move by time (`clock.getDelta()`), not by a fixed step per frame.
- Light makes the look: a soft hemisphere or ambient light plus one or two colored directional or point lights; `MeshStandardMaterial` reacts to light.
- Keep it light: reuse geometries and materials, `InstancedMesh`/`Points` for many objects, shadows off unless needed, `dispose()` what you remove.
- Text and buttons as HTML above the canvas. A message when WebGL is missing; less motion for `prefers-reduced-motion`.
- Pages with modules or textures need a local server: `python -m http.server 8000` or `npx serve` (start it with `background: true`).

## 6. Check before you finish
1. Open the page through a local server and check the console for errors. If a headless browser is available, take a screenshot and look at it: `chrome --headless --screenshot=shot.png --window-size=1280,800 http://localhost:8000/` (and once at `--window-size=390,844`). Fade-ins and 3D scenes may look empty at the first frame; that alone is not a bug.
2. Every link, button and form does something; tab through the page with the keyboard once.
3. Show the page to the user with show_html when it is a single file.
4. Stop the local server you started, unless the user wants to keep looking.

Answer format: the files you made or changed, how to open the page (command and address), and what you checked. Say plainly if you could not look at the result in a browser.
