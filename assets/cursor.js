(() => {
  'use strict';
  const RING_SIZE = 36;
  const EASE = .2;
  const PULL_STRENGTH = .18;
  const PULL_LIMIT = 7;
  const OUTLINED_CONTROLS = '.hero-actions a, .nav-links a, .text-link, .choices button, .client-nav button, .footer-links a';
  const root = document.documentElement;
  const enabled = matchMedia('(hover: hover) and (pointer: fine) and (prefers-reduced-motion: no-preference)');
  const cursor = document.createElement('div');
  cursor.className = 'magnetic-cursor';
  cursor.setAttribute('aria-hidden', 'true');
  cursor.innerHTML = '<i class="cursor-light"></i><i class="cursor-ring"></i><i class="cursor-dot"></i>';
  const confetti = document.createElement('div');
  confetti.className = 'cursor-confetti';
  confetti.setAttribute('aria-hidden', 'true');
  document.body.append(cursor, confetti);
  const [light, ring, dot] = cursor.children;
  const point = { x: 0, y: 0 };
  const shape = { x: 0, y: 0, w: RING_SIZE, h: RING_SIZE, radius: RING_SIZE / 2 };
  const pulled = new Map();
  let frame = 0;
  let active = false;
  let pressed = false;
  let hovered = null;
  let reward = null;

  function clearReward() {
    if (!reward) return;
    reward.onfinish = null;
    reward.cancel();
    reward = null;
    confetti.replaceChildren();
  }

  function celebrate() {
    if (!active || !enabled.matches) return;
    clearReward();
    const colors = ['#2dd4bf', '#60a5fa', '#a78bfa', '#fb7185', '#fbbf24'];
    const count = 18;
    const duration = 640;
    confetti.style.left = point.x + 'px';
    confetti.style.top = point.y + 'px';
    for (let i = 0; i < count; i++) {
      const angle = (i + Math.random() * .7) * 2 * Math.PI / count;
      const x = Math.cos(angle);
      const y = Math.sin(angle);
      const distance = 39 + Math.random() * 36;
      const spin = (i % 2 === 0 ? 1 : -1) * (180 + Math.random() * 270);
      const particle = document.createElement('i');
      particle.style.backgroundColor = colors[i % colors.length];
      confetti.append(particle);
      particle.animate([
        { transform: `translate(${x * 18}px, ${y * 18}px) rotate(${angle}rad)` },
        { transform: `translate(${x * distance}px, ${y * distance + 12}px) rotate(${spin * .65}deg)`, offset: .55 },
        { transform: `translate(${x * (distance + 9)}px, ${y * (distance + 9) + 40}px) rotate(${spin}deg)`, opacity: 0 },
      ], { duration, easing: 'cubic-bezier(.16, .72, .32, 1)' });
    }
    reward = ring.animate([
      { opacity: 0 },
      { opacity: 0, offset: .64 },
      { opacity: 1 },
    ], { duration });
    reward.onfinish = clearReward;
  }

  function ease(value, goal) {
    return Math.abs(goal - value) < .1 ? goal : value + (goal - value) * EASE;
  }

  function pull(distance) {
    return Math.min(PULL_LIMIT, Math.max(-PULL_LIMIT, distance * PULL_STRENGTH));
  }

  function moveControl(control, offset, x, y) {
    const nextX = ease(offset.x, x);
    const nextY = ease(offset.y, y);
    if (nextX !== offset.x || nextY !== offset.y) {
      offset.x = nextX;
      offset.y = nextY;
      control.style.setProperty('--cursor-pull', `${nextX}px ${nextY}px`);
    }
    return nextX !== x || nextY !== y;
  }

  function releaseControl(control) {
    control.removeAttribute('data-cursor-pulled');
    control.style.removeProperty('--cursor-pull');
    pulled.delete(control);
  }

  function position(element, x, y, width, height, radius) {
    element.style.transform = `translate3d(${x}px, ${y}px, 0)`;
    element.style.width = width + 'px';
    element.style.height = height + 'px';
    element.style.borderRadius = radius + 'px';
  }

  function lightAt(element, x, y) {
    element.style.setProperty('--light-x', (point.x - x) + 'px');
    element.style.setProperty('--light-y', (point.y - y) + 'px');
  }

  function paint() {
    frame = 0;
    const hit = document.elementFromPoint(point.x, point.y);
    if (!hit || hit.closest('textarea, input:not([type=radio]), [contenteditable=true]')) {
      hide();
      return;
    }
    const control = hit.closest('a[href], button:enabled, .appearance label');
    const installLink = control?.matches('.footer-cta');
    if (hovered !== control) {
      hovered?.removeAttribute('data-hover-light');
      if (installLink) control.setAttribute('data-hover-light', '');
    }
    hovered = control;

    const magnetic = control && !control.matches('.brand, .hero-logo, .loupe') ? control : null;
    const diameter = pressed ? 29 : RING_SIZE;
    let goal = { x: point.x, y: point.y, w: diameter, h: diameter, radius: diameter / 2 };
    let followsBorder = false;
    let moving = false;
    let offset;
    if (magnetic) {
      const box = magnetic.getBoundingClientRect();
      const radius = Math.min(parseFloat(getComputedStyle(magnetic).borderTopLeftRadius) || 3, box.height / 2);
      offset = pulled.get(magnetic);
      if (!offset) {
        offset = { x: 0, y: 0 };
        pulled.set(magnetic, offset);
        magnetic.setAttribute('data-cursor-pulled', '');
      }
      // Measure from the resting box so the control never chases its own movement.
      const left = box.left - offset.x;
      const top = box.top - offset.y;
      const centerX = left + box.width / 2;
      const centerY = top + box.height / 2;
      moving = moveControl(magnetic, offset, pull(point.x - centerX), pull(point.y - centerY));

      const lightX = left + offset.x;
      const lightY = top + offset.y;
      position(light, lightX, lightY, box.width, box.height, radius);
      lightAt(light, lightX, lightY);
      followsBorder = installLink || magnetic.matches(OUTLINED_CONTROLS) || (box.width <= 112 && box.height <= 48);
      if (followsBorder) {
        const gap = 2;
        goal = { x: centerX, y: centerY, w: box.width + gap * 2, h: box.height + gap * 2, radius: radius + gap };
      }
    }
    for (const [element, previousOffset] of pulled) {
      if (element === magnetic) continue;
      if (moveControl(element, previousOffset, 0, 0)) moving = true;
      else releaseControl(element);
    }

    for (const key of Object.keys(shape)) {
      shape[key] = followsBorder ? ease(shape[key], goal[key]) : goal[key];
      if (shape[key] !== goal[key]) moving = true;
    }
    const ringX = shape.x - shape.w / 2 + (followsBorder ? offset.x : 0);
    const ringY = shape.y - shape.h / 2 + (followsBorder ? offset.y : 0);
    position(ring, ringX, ringY, shape.w, shape.h, shape.radius);
    dot.style.transform = `translate3d(${point.x - 2.5}px, ${point.y - 2.5}px, 0)`;
    light.classList.toggle('is-hovered', Boolean(magnetic));
    ring.classList.toggle('is-hovered', Boolean(control));
    if (control) lightAt(ring, ringX, ringY);
    if (moving) frame = requestAnimationFrame(paint);
  }
  function schedule() { if (!frame) frame = requestAnimationFrame(paint); }

  function hide() {
    clearReward();
    active = false;
    pressed = false;
    hovered?.removeAttribute('data-hover-light');
    hovered = null;
    for (const control of pulled.keys()) releaseControl(control);
    light.classList.remove('is-hovered');
    ring.classList.remove('is-hovered');
    root.classList.remove('custom-cursor');
    cancelAnimationFrame(frame);
    frame = 0;
  }

  function track() {
    if (!active) return;
    schedule();
  }

  function move(event) {
    if (!enabled.matches || event.pointerType !== 'mouse') { hide(); return; }
    point.x = event.clientX;
    point.y = event.clientY;
    if (!active) {
      Object.assign(shape, { x: point.x, y: point.y, w: RING_SIZE, h: RING_SIZE, radius: RING_SIZE / 2 });
      active = true;
      root.classList.add('custom-cursor');
    }
    track();
  }
  window.addEventListener('pointermove', move, { passive: true });
  document.addEventListener('logo-replay', celebrate);
  document.addEventListener('pointerover', track, { passive: true });
  document.addEventListener('pointerout', track, { passive: true });
  window.addEventListener('pointerdown', event => { pressed = true; move(event); }, { passive: true });
  window.addEventListener('pointerup', () => { pressed = false; if (active) schedule(); });
  document.addEventListener('scroll', track, { capture: true, passive: true });
  window.addEventListener('resize', track);
  window.addEventListener('keydown', hide, true);
  window.addEventListener('blur', hide);
  window.addEventListener('pointercancel', hide);
  root.addEventListener('pointerleave', hide);
  document.addEventListener('visibilitychange', hide);
  enabled.addEventListener('change', hide);
})();
