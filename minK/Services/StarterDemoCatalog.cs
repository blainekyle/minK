using System;
using System.IO;
using System.Text;

namespace mink.Services
{
    /// <summary>
    /// Three-file Rainbow Splatter Trail starter workspace adapted from blainekyle.github.io,
    /// split into index.html (Tab 1), style.css (Tab 2), and script.js (Tab 3) to demonstrate
    /// live multi-tab HTML + CSS + JS preview linking out of the box.
    /// </summary>
    public static class StarterDemoCatalog
    {
        public const string HtmlFileName = "index.html";
        public const string CssFileName = "style.css";
        public const string JsFileName = "script.js";

        public static string GetDefaultStagedDirectory() =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "minK",
                "StarterDemo");

        /// <summary>
        /// Materializes index.html, style.css, and script.js into the local StarterDemo folder on disk
        /// when initializing a fresh starter workspace so closing style.css or script.js in the editor
        /// continues rendering their effects (and allows reopening them via editor hyperlinks/context menu)
        /// unless the user moves or deletes those files from disk.
        /// </summary>
        public static string? EnsureStagedFilesOnDisk(string? customDirectory = null)
        {
            try
            {
                string dir = string.IsNullOrWhiteSpace(customDirectory)
                    ? GetDefaultStagedDirectory()
                    : Path.GetFullPath(customDirectory);
                Directory.CreateDirectory(dir);

                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                File.WriteAllText(Path.Combine(dir, HtmlFileName), HtmlContent, utf8NoBom);
                File.WriteAllText(Path.Combine(dir, CssFileName), CssContent, utf8NoBom);
                File.WriteAllText(Path.Combine(dir, JsFileName), JsContent, utf8NoBom);
                return dir;
            }
            catch
            {
                return null;
            }
        }

        public const string HtmlContent = """
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Rainbow Splatter Trail — minK</title>
  <link rel="stylesheet" href="style.css" />
</head>
<body>
  <canvas id="wallpaperCanvas"></canvas>

  <aside class="stage-hud" aria-label="minK Workspace Hint">
    <div class="hud-row">
      <svg class="hud-glyph" viewBox="0 0 145.24 198.03" fill="currentColor" aria-hidden="true">
        <path d="M63.06,44.73l2.89,1.89c-4.23-.17-7.87,4.4-6.93,8.52.94,4.13,5.97,6.69,9.93,5.19,3.96-1.5,6.06-6.54,4.51-10.48-1.54-3.94-6.32-6.21-10.4-5.13Z"/>
        <path d="M139.41,63.26c-7-14.07-14.16-28.39-25.07-39.69C96.13,4.7,67.91-3.81,42.26,1.61c-11.1,2.34-21.86,7.25-29.9,15.26C4.32,24.88-.74,36.18.09,47.5c1.3,17.73,16.04,31.5,31.37,40.51,14.63,8.59,30.76,14.63,47.44,17.75,9.82,1.84,20.52,2.55,29.31-2.2,5.49-2.97,9.7-7.8,13.79-12.53,7.75-8.96,15.49-17.93,23.24-26.89l-5.83-.88ZM87.15,90.41c-8.35,3.73-18.14,3.32-26.8.4-13.94-4.7-25.64-16.1-29.91-30.17-4.27-14.08-.65-30.46,9.74-40.87s27.31-13.98,40.72-7.95l-8.04-1.29c19.39,5.83,33.9,25.11,34.13,45.35.16,14.06-7.01,28.8-19.84,34.54Z"/>
        <path d="M90.32,171.87c.04-.16-3.1-1.12-6.38-2.08-10.24-2.49-32.19-9.31-52.32-28.64C14.5,124.7,6.66,106.84,3.18,97.09c-1.06-4.28-2.12-8.56-3.18-12.84.59,15.65,3.17,28,6.88,37.82l.08.28c5.33,25.54,11.95,50.81,19.84,75.68,3.93-13.26,7.86-26.52,11.8-39.78h.01c23.43,12.58,51.61,14.09,51.73,13.62Z"/>
      </svg>
      <span class="hud-title">minK</span>
      <span class="hud-sep">//</span>
      <span class="hud-files">index.html + style.css + script.js</span>
    </div>
    <p class="hud-sub">Move or click in preview to paint • pause 4s for constellations</p>
  </aside>

  <script src="script.js"></script>
</body>
</html>
""";

        public const string CssContent = """
*, *::before, *::after {
  box-sizing: border-box;
}

html, body {
  margin: 0;
  padding: 0;
  width: 100%;
  height: 100%;
  overflow: hidden;
  background-color: #000000;
  color: #ffffff;
  font-family: 'Inter', -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif;
  -webkit-tap-highlight-color: transparent;
  user-select: none;
  -webkit-user-select: none;
}

#wallpaperCanvas {
  position: fixed;
  inset: 0;
  display: block;
  width: 100vw;
  height: 100vh;
  z-index: 1;
  cursor: crosshair;
}

.stage-hud {
  position: fixed;
  left: 16px;
  bottom: 16px;
  z-index: 10;
  pointer-events: none;
  padding: 10px 14px;
  border-radius: 10px;
  background: rgba(10, 11, 16, 0.72);
  border: 1px solid rgba(255, 255, 255, 0.12);
  backdrop-filter: blur(10px);
  -webkit-backdrop-filter: blur(10px);
  box-shadow: 0 10px 28px rgba(0, 0, 0, 0.65);
}

.hud-row {
  display: flex;
  align-items: center;
  gap: 8px;
  font-family: ui-monospace, 'Cascadia Code', Consolas, monospace;
  font-size: 11.5px;
  letter-spacing: 0.04em;
}

.hud-glyph {
  width: 13px;
  height: 17px;
  color: #38bdf8;
  flex-shrink: 0;
}

.hud-title {
  font-weight: 700;
  color: #f8fafc;
}

.hud-sep {
  color: rgba(255, 255, 255, 0.28);
}

.hud-files {
  color: #7dd3fc;
}

.hud-sub {
  margin: 5px 0 0 0;
  font-size: 11px;
  color: rgba(226, 232, 240, 0.64);
}
""";

        public const string JsContent = """
// Rainbow Splatter Trail & Idle Constellation Toy (from blainekyle.github.io)

// --- Canvas Setup (High-DPI aware) ---
const canvas = document.getElementById('wallpaperCanvas');
const ctx = canvas.getContext('2d', { alpha: false });
let width = window.innerWidth;
let height = window.innerHeight;
let dpr = Math.min(window.devicePixelRatio || 1, 2);

function syncCanvasMetrics() {
  width = window.innerWidth;
  height = window.innerHeight;
  dpr = Math.min(window.devicePixelRatio || 1, 2);
  canvas.width = Math.floor(width * dpr);
  canvas.height = Math.floor(height * dpr);
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
}
syncCanvasMetrics();

// --- Configuration ---
const PARTICLE_COUNT_MOUSE = 4;
const PARTICLE_LIFESPAN_MOUSE = 216;
const PARTICLE_SPEED_MOUSE_MULTIPLIER = 0.22;
const PARTICLE_LIFESPAN_IDLE_RANDOM = 200;
const PARTICLE_BASE_SIZE = 4;
const MOUSE_INACTIVITY_TIMEOUT = 4000; // ms
const IDLE_DROPLET_SPAWN_INTERVAL = 70; // ms

const SHAPE_FORMATION_DELAY = 4000; // ms after idle starts
const NUM_SHAPES_TO_FORM = 10;
const PARTICLES_PER_SHAPE_TARGET = 40;
const SHAPE_LIFESPAN_MULTIPLIER = 4.0;
const SPARKLE_CHANCE_SHAPE = 0.32;

const SHAPE_SCALE = 1.5;
const SHAPE_SLOW_SPIN_DURATION = 300; // frames
const SHAPE_FAST_SPIN_DURATION = 180; // frames
const SHAPE_SPIN_SPEED_SLOW = 0.005; // rad/frame
const SHAPE_SPIN_SPEED_FAST = 0.025; // rad/frame
const SHAPE_DISINTEGRATE_SPEED = 1.5;

const MAX_ACTIVE_PARTICLES = 1400;

// --- Global State ---
let particles = [];
let activeShapes = [];
let hue = 0;
let mouseX = width / 2;
let mouseY = height / 2;
let hasPrevPointer = false;
let prevMouseX = mouseX;
let prevMouseY = mouseY;
let lastMouseMoveTime = Date.now();
let isIdleMode = false;
let idleDropletTimer = null;
let shapeFormationTimeoutId = null;

// --- Basic Shape Definitions (centered at 0,0) ---
const basicShapeTemplates = [
  {
    name: 'triangle',
    points: [{ x: 0, y: -15 }, { x: 13, y: 7.5 }, { x: -13, y: 7.5 }]
  },
  {
    name: 'square',
    points: [{ x: -10, y: -10 }, { x: 10, y: -10 }, { x: 10, y: 10 }, { x: -10, y: 10 }]
  },
  {
    name: 'circle',
    points: [
      { x: 0, y: -12 }, { x: 8.5, y: -8.5 }, { x: 12, y: 0 }, { x: 8.5, y: 8.5 },
      { x: 0, y: 12 }, { x: -8.5, y: 8.5 }, { x: -12, y: 0 }, { x: -8.5, y: -8.5 }
    ]
  },
  {
    name: 'cross',
    points: [
      { x: -3, y: -10 }, { x: 3, y: -10 }, { x: 3, y: -3 }, { x: 10, y: -3 },
      { x: 10, y: 3 }, { x: 3, y: 3 }, { x: 3, y: 10 }, { x: -3, y: 10 },
      { x: -3, y: 3 }, { x: -10, y: 3 }, { x: -10, y: -3 }, { x: -3, y: -3 }
    ]
  },
  {
    name: 'star',
    points: [
      { x: 0, y: -15 }, { x: 4.4, y: -4.6 }, { x: 14.3, y: -4.6 }, { x: 7, y: 2.3 },
      { x: 8.8, y: 12.1 }, { x: 0, y: 7.5 }, { x: -8.8, y: 12.1 }, { x: -7, y: 2.3 },
      { x: -14.3, y: -4.6 }, { x: -4.4, y: -4.6 }
    ]
  }
];

// --- Particle Class ---
class Particle {
  constructor(x, y, color, size, type = 'mouse') {
    this.x = x;
    this.y = y;
    this.size = Math.random() * size + PARTICLE_BASE_SIZE / 2;
    this.initialSize = this.size;
    this.color = { ...color };
    this.type = type; // 'mouse', 'idle_random', 'shape_forming', 'shape_active'
    this.opacity = 1;
    this.isSparkle = false;
    this.sparkleSeed = Math.random() * 100;
    this.shapeTargetX = 0;
    this.shapeTargetY = 0;
    this.isAtShapeTarget = false;
    this.formationSpeed = Math.random() * 0.04 + 0.02;
    this.shapePointRelX = 0;
    this.shapePointRelY = 0;
    this.parentShape = null;

    if (this.type === 'mouse') {
      const angle = Math.random() * Math.PI * 2;
      const speed = (Math.random() * 2.5 + 0.5) * PARTICLE_SPEED_MOUSE_MULTIPLIER;
      this.vx = Math.cos(angle) * speed;
      this.vy = Math.sin(angle) * speed;
      this.life = PARTICLE_LIFESPAN_MOUSE + Math.random() * 40;
    } else if (this.type === 'idle_random') {
      const angle = Math.random() * Math.PI * 2;
      const speed = Math.random() * 1.5 + 0.3;
      this.vx = Math.cos(angle) * speed;
      this.vy = Math.sin(angle) * speed;
      this.life = PARTICLE_LIFESPAN_IDLE_RANDOM + Math.random() * 40;
    } else if (this.type === 'shape_forming' || this.type === 'shape_active') {
      this.vx = 0;
      this.vy = 0;
      this.life = PARTICLE_LIFESPAN_IDLE_RANDOM * SHAPE_LIFESPAN_MULTIPLIER;
      this.isSparkle = Math.random() < SPARKLE_CHANCE_SHAPE;
      if (this.isSparkle) this.color.l = Math.min(100, this.color.l + 25);
    } else {
      this.vx = 0;
      this.vy = 0;
      this.life = PARTICLE_LIFESPAN_IDLE_RANDOM;
    }
    this.initialLife = this.life;
  }

  update(now) {
    this.life--;
    const lifeRatio = Math.max(0, this.life / this.initialLife);
    this.opacity = lifeRatio;
    const currentBaseSize = this.initialSize * lifeRatio;

    if (this.type === 'mouse' || this.type === 'idle_random') {
      this.x += this.vx;
      this.y += this.vy;
      this.vx *= 0.97;
      this.vy *= 0.97;
      this.size = currentBaseSize;
    } else if (this.type === 'shape_forming') {
      if (!this.isAtShapeTarget) {
        const dx = this.shapeTargetX - this.x;
        const dy = this.shapeTargetY - this.y;
        const dist = Math.sqrt(dx * dx + dy * dy);
        if (dist > 1) {
          this.x += (dx / dist) * Math.min(dist, dist * this.formationSpeed);
          this.y += (dy / dist) * Math.min(dist, dist * this.formationSpeed);
        } else {
          this.isAtShapeTarget = true;
          this.x = this.shapeTargetX;
          this.y = this.shapeTargetY;
          if (this.parentShape) this.parentShape.checkIfFormed();
        }
      }
    } else if (this.type === 'shape_active') {
      if (this.parentShape && this.parentShape.state === 'disintegrating') {
        this.x += this.vx;
        this.y += this.vy;
        this.vx *= 0.98;
        this.vy *= 0.98;
      }
    }

    if (this.isSparkle && (this.type === 'shape_forming' || this.type === 'shape_active')) {
      this.opacity = lifeRatio * (0.7 + Math.sin(now * 0.025 + this.sparkleSeed) * 0.3);
      this.size = currentBaseSize * (1 + Math.sin(now * 0.035 + this.sparkleSeed + 50) * 0.25);
    } else {
      this.size = currentBaseSize;
    }
  }

  draw() {
    if (this.size <= 0.1 || this.opacity <= 0) return;
    const r = Math.max(0.1, this.size);
    const { h, s, l } = this.color;

    // Bioluminescent halo
    if (r > 0.8 && this.opacity > 0.08) {
      ctx.beginPath();
      ctx.arc(this.x, this.y, r * 2.35, 0, Math.PI * 2);
      ctx.fillStyle = `hsla(${h}, ${s}%, ${l}%, ${(this.opacity * 0.14).toFixed(3)})`;
      ctx.fill();
    }

    // Core droplet
    ctx.beginPath();
    ctx.arc(this.x, this.y, r, 0, Math.PI * 2);
    ctx.fillStyle = `hsla(${h}, ${s}%, ${l}%, ${this.opacity.toFixed(3)})`;
    ctx.fill();
  }
}

// --- Shape Object Class ---
class ShapeObject {
  constructor(x, y, shapeTemplate, initialHue) {
    this.anchorX = x;
    this.anchorY = y;
    this.template = shapeTemplate;
    this.particles = [];
    this.state = 'forming'; // 'forming', 'spinning_slow', 'spinning_fast', 'disintegrating', 'done'
    this.currentAngle = Math.random() * Math.PI * 2;
    this.spinSpeed = 0;
    this.age = 0;
    this.baseHue = initialHue;
  }

  addParticle(particle, targetRelX, targetRelY) {
    particle.parentShape = this;
    particle.type = 'shape_forming';
    particle.shapePointRelX = targetRelX;
    particle.shapePointRelY = targetRelY;

    const cos = Math.cos(this.currentAngle);
    const sin = Math.sin(this.currentAngle);
    const rotatedX = targetRelX * cos - targetRelY * sin;
    const rotatedY = targetRelX * sin + targetRelY * cos;
    particle.shapeTargetX = this.anchorX + rotatedX * SHAPE_SCALE;
    particle.shapeTargetY = this.anchorY + rotatedY * SHAPE_SCALE;

    particle.isAtShapeTarget = false;
    particle.life = PARTICLE_LIFESPAN_IDLE_RANDOM * SHAPE_LIFESPAN_MULTIPLIER;
    particle.initialLife = particle.life;
    this.particles.push(particle);
  }

  checkIfFormed() {
    if (this.state !== 'forming') return;
    if (this.particles.length < PARTICLES_PER_SHAPE_TARGET * 0.7) return;

    for (const p of this.particles) {
      if (!p.isAtShapeTarget) return;
    }
    this.state = 'spinning_slow';
    this.spinSpeed = SHAPE_SPIN_SPEED_SLOW;
    this.particles.forEach((p) => { p.type = 'shape_active'; });
  }

  update() {
    if (this.state === 'done') return;
    this.age++;

    if (this.state === 'spinning_slow') {
      this.currentAngle += this.spinSpeed;
      if (this.age > SHAPE_SLOW_SPIN_DURATION) {
        this.state = 'spinning_fast';
        this.spinSpeed = SHAPE_SPIN_SPEED_FAST;
        this.age = 0;
      }
    } else if (this.state === 'spinning_fast') {
      this.currentAngle += this.spinSpeed;
      if (this.age > SHAPE_FAST_SPIN_DURATION) {
        this.state = 'disintegrating';
        this.disintegrate();
      }
    } else if (this.state === 'disintegrating') {
      let allFaded = true;
      for (const p of this.particles) {
        if (p.life > 0) {
          allFaded = false;
          break;
        }
      }
      if (allFaded) this.state = 'done';
    }

    if (this.state === 'spinning_slow' || this.state === 'spinning_fast') {
      const cos = Math.cos(this.currentAngle);
      const sin = Math.sin(this.currentAngle);
      for (const p of this.particles) {
        const rotatedX = p.shapePointRelX * cos - p.shapePointRelY * sin;
        const rotatedY = p.shapePointRelX * sin + p.shapePointRelY * cos;
        p.x = this.anchorX + rotatedX * SHAPE_SCALE;
        p.y = this.anchorY + rotatedY * SHAPE_SCALE;
      }
    }
  }

  disintegrate() {
    for (const p of this.particles) {
      p.life = Math.min(p.life, PARTICLE_LIFESPAN_IDLE_RANDOM / 2);
      const angle = Math.atan2(p.y - this.anchorY, p.x - this.anchorX) + (Math.random() - 0.5) * 0.5;
      const speed = SHAPE_DISINTEGRATE_SPEED + Math.random();
      p.vx = Math.cos(angle) * speed;
      p.vy = Math.sin(angle) * speed;
    }
  }
}

function wakeFromIdle() {
  if (!isIdleMode) return;
  isIdleMode = false;
  clearTimeout(shapeFormationTimeoutId);
  if (idleDropletTimer) clearInterval(idleDropletTimer);

  activeShapes.forEach((shape) => {
    if (shape.state !== 'disintegrating' && shape.state !== 'done') {
      shape.state = 'disintegrating';
      shape.disintegrate();
      shape.particles.forEach((p) => {
        p.life = Math.min(p.life, PARTICLE_LIFESPAN_IDLE_RANDOM / 3);
      });
    }
  });
}

function spawnMouseDropletsAt(x, y) {
  hue = (hue + 3.5) % 360;
  for (let i = 0; i < PARTICLE_COUNT_MOUSE; i++) {
    particles.push(
      new Particle(
        x,
        y,
        { h: (hue + i * 10) % 360, s: 100, l: 70 },
        PARTICLE_BASE_SIZE * 1.2,
        'mouse'
      )
    );
  }
  if (particles.length > MAX_ACTIVE_PARTICLES) {
    particles.splice(0, particles.length - MAX_ACTIVE_PARTICLES);
  }
}

// --- Event Handlers ---
function handlePointerMove(clientX, clientY) {
  mouseX = clientX;
  mouseY = clientY;
  lastMouseMoveTime = Date.now();
  wakeFromIdle();

  if (!hasPrevPointer) {
    prevMouseX = mouseX;
    prevMouseY = mouseY;
    hasPrevPointer = true;
    spawnMouseDropletsAt(mouseX, mouseY);
    return;
  }

  const dx = mouseX - prevMouseX;
  const dy = mouseY - prevMouseY;
  const dist = Math.hypot(dx, dy);
  const steps = Math.min(5, Math.max(1, Math.floor(dist / 16)));

  for (let s = 1; s <= steps; s++) {
    const t = s / steps;
    spawnMouseDropletsAt(prevMouseX + dx * t, prevMouseY + dy * t);
  }

  prevMouseX = mouseX;
  prevMouseY = mouseY;
}

function handleCanvasBurst(clientX, clientY) {
  lastMouseMoveTime = Date.now();
  wakeFromIdle();
  const burstCount = 18;
  const baseHue = hue;
  for (let i = 0; i < burstCount; i++) {
    const angle = (i / burstCount) * Math.PI * 2 + (Math.random() - 0.5) * 0.15;
    const p = new Particle(
      clientX,
      clientY,
      { h: (baseHue + i * 8) % 360, s: 100, l: 74 },
      PARTICLE_BASE_SIZE * 1.35,
      'mouse'
    );
    const speed = 1.4 + Math.random() * 1.3;
    p.vx = Math.cos(angle) * speed;
    p.vy = Math.sin(angle) * speed;
    particles.push(p);
  }
}

// --- Idle Mode Logic ---
function checkIdleStatus() {
  if (Date.now() - lastMouseMoveTime > MOUSE_INACTIVITY_TIMEOUT && !isIdleMode) {
    isIdleMode = true;
    hasPrevPointer = false;
    startIdleDroplets();
    clearTimeout(shapeFormationTimeoutId);
    shapeFormationTimeoutId = setTimeout(startShapesFormation, SHAPE_FORMATION_DELAY);
  }
}

function startIdleDroplets() {
  if (idleDropletTimer) clearInterval(idleDropletTimer);
  idleDropletTimer = setInterval(() => {
    if (!isIdleMode || activeShapes.some((s) => s.state !== 'done')) return;
    if (particles.length >= MAX_ACTIVE_PARTICLES) return;

    const x = Math.random() * width;
    const y = Math.random() * height;
    const randomHue = Math.random() * 360;
    particles.push(
      new Particle(x, y, { h: randomHue, s: 90, l: 60 }, PARTICLE_BASE_SIZE * 0.9, 'idle_random')
    );
  }, IDLE_DROPLET_SPAWN_INTERVAL);
}

function startShapesFormation() {
  if (!isIdleMode || activeShapes.some((s) => s.state !== 'done' && s.state !== 'disintegrating')) return;

  activeShapes = [];

  const availableIdleParticles = particles.filter((p) => p.type === 'idle_random');
  availableIdleParticles.sort(() => 0.5 - Math.random());

  let particlePoolIndex = 0;

  for (let i = 0; i < NUM_SHAPES_TO_FORM; i++) {
    const shapeX = Math.random() * (width * 0.8) + (width * 0.1);
    const shapeY = Math.random() * (height * 0.74) + (height * 0.08);
    const template = basicShapeTemplates[Math.floor(Math.random() * basicShapeTemplates.length)];
    const shapeHue = (hue + i * (360 / NUM_SHAPES_TO_FORM)) % 360;

    const newShape = new ShapeObject(shapeX, shapeY, template, shapeHue);

    for (let j = 0; j < PARTICLES_PER_SHAPE_TARGET; j++) {
      const shapePointDef = template.points[j % template.points.length];
      let p;

      if (particlePoolIndex < availableIdleParticles.length) {
        p = availableIdleParticles[particlePoolIndex++];
      } else {
        const spawnX = shapeX + (Math.random() - 0.5) * 50;
        const spawnY = shapeY + (Math.random() - 0.5) * 50;
        p = new Particle(
          spawnX,
          spawnY,
          { h: (shapeHue + j * 5) % 360, s: 100, l: 70 },
          PARTICLE_BASE_SIZE,
          'shape_forming'
        );
        particles.push(p);
      }

      p.color.h = (shapeHue + j * (360 / PARTICLES_PER_SHAPE_TARGET / 2)) % 360;
      p.color.s = 100;
      p.color.l = 75;
      newShape.addParticle(p, shapePointDef.x, shapePointDef.y);
    }
    activeShapes.push(newShape);
  }
}

function updateActiveShapes() {
  for (let i = activeShapes.length - 1; i >= 0; i--) {
    const shape = activeShapes[i];
    shape.update();
    if (shape.state === 'done') {
      activeShapes.splice(i, 1);
    }
  }
  if (isIdleMode && activeShapes.length === 0 && (Date.now() - lastMouseMoveTime > MOUSE_INACTIVITY_TIMEOUT)) {
    clearTimeout(shapeFormationTimeoutId);
    shapeFormationTimeoutId = setTimeout(startShapesFormation, SHAPE_FORMATION_DELAY / 2);
  }
}

// --- Animation Loop ---
function animate() {
  ctx.fillStyle = '#000000';
  ctx.fillRect(0, 0, width, height);

  const now = Date.now();
  for (let i = particles.length - 1; i >= 0; i--) {
    const p = particles[i];
    p.update(now);
    p.draw();
    if (p.life <= 0 || p.size <= 0.05 || p.opacity <= 0.01) {
      particles.splice(i, 1);
    }
  }

  checkIdleStatus();
  if (isIdleMode || activeShapes.length > 0) {
    updateActiveShapes();
  }

  hue = (hue + 0.2) % 360;
  requestAnimationFrame(animate);
}

// --- Seed an initial arc on startup so the preview stage opens alive ---
(function seedInitialTrail() {
  const cx = width * 0.5;
  const cy = height * 0.46;
  const r = Math.min(width, height) * 0.24;
  for (let step = 0; step <= 28; step++) {
    const a = -0.9 + (step / 28) * 3.8;
    const px = cx + Math.cos(a) * r * (0.65 + (step / 56));
    const py = cy + Math.sin(a) * r * 0.72;
    spawnMouseDropletsAt(px, py);
  }
  handleCanvasBurst(cx + Math.cos(2.9) * r, cy + Math.sin(2.9) * r * 0.72);
  // Transition smoothly into idle droplets & constellations right as the welcome spiral fades
  lastMouseMoveTime = Date.now() - MOUSE_INACTIVITY_TIMEOUT + 1200;
})();

// --- Initialization ---
window.addEventListener('mousemove', (e) => handlePointerMove(e.clientX, e.clientY));
window.addEventListener('mouseleave', () => { hasPrevPointer = false; });

canvas.addEventListener('mousedown', (e) => {
  if (e.button === 0) handleCanvasBurst(e.clientX, e.clientY);
});

canvas.addEventListener('touchstart', (e) => {
  if (e.touches.length > 0) {
    hasPrevPointer = false;
    handleCanvasBurst(e.touches[0].clientX, e.touches[0].clientY);
  }
}, { passive: true });

canvas.addEventListener('touchmove', (e) => {
  e.preventDefault();
  if (e.touches.length > 0) {
    handlePointerMove(e.touches[0].clientX, e.touches[0].clientY);
  }
}, { passive: false });

window.addEventListener('resize', syncCanvasMetrics);

animate();
""";
    }
}
