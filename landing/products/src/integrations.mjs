// Sample each logo and the browser's line breaks so the code can resolve
// into the artwork before the original, accessible HTML takes over.
function integrationShape(el, bounds, columns) {
  const rect = el.getBoundingClientRect()
  const x = rect.left - bounds.left
  const y = rect.top - bounds.top
  const mask = document.createElement('canvas')
  mask.width = Math.ceil(rect.width)
  mask.height = Math.ceil(rect.height)
  const ink = mask.getContext('2d', {willReadFrequently: true})
  const img = el.querySelector('img')
  if (img && img.naturalWidth) {
    const box = img.getBoundingClientRect()
    const scale = Math.min(box.width / img.naturalWidth, box.height / img.naturalHeight)
    const w = img.naturalWidth * scale, h = img.naturalHeight * scale
    ink.drawImage(img, box.left - rect.left + (box.width - w) / 2,
      box.top - rect.top + (box.height - h) / 2, w, h)
  }
  const style = getComputedStyle(el)
  ink.font = style.fontWeight + ' ' + style.fontSize + ' ' + style.fontFamily
  ink.fillStyle = style.color
  ink.letterSpacing = style.letterSpacing
  const text = el.lastChild
  const range = document.createRange()
  const metrics = ink.measureText('Mg')
  const baseline = ((metrics.fontBoundingBoxAscent ?? metrics.actualBoundingBoxAscent) -
    (metrics.fontBoundingBoxDescent ?? metrics.actualBoundingBoxDescent)) / 2
  for (const word of text.data.matchAll(/\S+/g)) {
    range.setStart(text, word.index)
    range.setEnd(text, word.index + word[0].length)
    const box = range.getBoundingClientRect()
    const label = style.textTransform === 'uppercase' ? word[0].toUpperCase() : word[0]
    ink.fillText(label, box.left - rect.left, box.top - rect.top + box.height / 2 + baseline)
  }

  const pixels = ink.getImageData(0, 0, mask.width, mask.height).data
  const bands = new Map()
  for (let py = 0; py < mask.height; py += 2) {
    for (let px = 0; px < mask.width; px += 2) {
      const i = (py * mask.width + px) * 4
      if (pixels[i + 3] < 65) continue
      const column = columns[Math.floor((x + px) / 17)]
      if (!bands.has(column)) bands.set(column, [])
      bands.get(column).push({x: x + px, y: y + py,
        color: 'rgb(' + pixels[i] + ',' + pixels[i + 1] + ',' + pixels[i + 2] + ')'})
    }
  }
  return {el, bands, center: y + rect.height / 2}
}

function matrixRain(section) {
  // Milliseconds from contact to the last rendered pixel, including the DOM handoff.
  const formation = 1100
  const handoff = 380
  const canvas = document.createElement('canvas')
  const ctx = canvas.getContext('2d')
  if (!ctx) return () => {}
  canvas.setAttribute('aria-hidden', 'true')
  section.prepend(canvas)
  const source = matrixRain.toString().replace(/\s+/g, '')
  const pitch = 15
  const active = new Map()
  let columns, width, height, frame, start
  function clear() {
    for (const el of active.keys()) el.style.removeProperty('opacity')
    active.clear()
  }
  function resize() {
    if (width === section.clientWidth && height === section.clientHeight) return
    clear()
    width = section.clientWidth
    height = section.clientHeight
    const scale = Math.min(devicePixelRatio, 2)
    canvas.width = Math.round(width * scale)
    canvas.height = Math.round(height * scale)
    ctx.scale(scale, scale)
    ctx.font = '13px Mono, monospace'
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    columns = Array.from({length: Math.ceil(width / 17)}, (_, i) => ({
      x: i * 17 + 8,
      length: 10 + Math.floor(Math.random() * 16),
      speed: height / (2800 + Math.random() * 570),
      delay: Math.random() * 320,
      seed: Math.floor(Math.random() * source.length)
    }))
  }
  resize()
  const size = new ResizeObserver(resize)
  size.observe(section)

  function assemble(el, bounds, replay) {
    if (el.querySelector('img')?.naturalWidth === 0) return
    const shape = integrationShape(el, bounds, columns)
    if (!shape.bands.size) return
    shape.replay = replay
    active.set(el, shape)
    el.style.opacity = '0'
  }
  const bounds = canvas.getBoundingClientRect()
  for (const el of section.querySelectorAll('p,h2,h3,li')) assemble(el, bounds, null)
  start = performance.now()
  function replay(event) {
    if (event.pointerType === 'touch' || !matchMedia('(hover:hover) and (pointer:fine)').matches) return
    const badge = event.target.closest('li')
    if (!badge || badge.contains(event.relatedTarget)) return
    assemble(badge, canvas.getBoundingClientRect(), performance.now() - start)
  }
  section.addEventListener('pointerover', replay)

  function stream(column, head, length, alpha) {
    const first = column.seed + Math.floor(head / pitch)
    for (let i = 0; i < length; i++) {
      const y = head - i * pitch
      if (y < -pitch) break
      if (y > height + pitch) continue
      ctx.globalAlpha = alpha * (1 - i / length) ** 1.5
      ctx.fillStyle = i === 0 ? '#e1f4ff' : i < 4 ? '#96caff' : '#5199f6'
      ctx.fillText(source[(first - i + source.length) % source.length], column.x, y)
    }
  }

  function resolve({el, center, bands, replay}, elapsed) {
    // Each band starts at the exact frame its stream crosses the artwork.
    const contact = column => replay === null ? column.delay + center / column.speed
      : replay + 320 + column.delay * .65
    const lastHit = Math.max(...Array.from(bands.keys(), contact))
    const opacity = Math.max(0, (elapsed - lastHit - (formation - handoff)) / handoff)
    if (opacity >= 1) {
      el.style.removeProperty('opacity')
      active.delete(el)
      return
    }
    el.style.opacity = String(opacity)
    for (const [column, points] of bands) {
      const age = elapsed - contact(column)
      const t = Math.min(1, Math.max(0, age / formation))
      if (replay !== null && age < 180) {
        stream(column, center + Math.min(0, age) * .17, 5, Math.max(0, 1 - Math.abs(age) / 480))
      }
      if (age < 0) continue
      const spread = 1 - (1 - t) ** 2
      ctx.globalAlpha = Math.min(1, t * 7) * (1 - opacity)
      ctx.fillStyle = '#96caff'
      for (const point of points) {
        if (t >= .42) ctx.fillStyle = point.color
        const x = column.x + (point.x - column.x) * spread
        const y = center + (point.y - center) * spread - Math.sin(t * Math.PI) * 5
        ctx.fillRect(x, y, 2 - t * .5, 2 - t * .5)
      }
    }
  }

  let last = -Infinity
  function draw(now) {
    frame = requestAnimationFrame(draw)
    if (now - last < (active.size ? 16 : 40)) return
    last = now
    const elapsed = now - start
    ctx.clearRect(0, 0, width, height)
    for (const column of columns) {
      const distance = (elapsed - column.delay) * column.speed
      const drop = Math.max(0, distance - height)
      const head = (distance - drop * .65) % (height + column.length * pitch)
      stream(column, head, column.length, drop ? .32 : .98)
    }
    for (const shape of active.values()) resolve(shape, elapsed)
  }
  draw(start)
  return () => {
    cancelAnimationFrame(frame)
    section.removeEventListener('pointerover', replay)
    size.disconnect()
    clear()
    canvas.remove()
  }
}

const section = document.querySelector('#integraciones')
if (section && 'IntersectionObserver' in window && 'ResizeObserver' in window) {
  const motion = matchMedia('(prefers-reduced-motion: reduce)')
  const staticView = new URLSearchParams(location.search).get('movimiento') === 'reducido'
  let visible = false
  let stop
  function sync() {
    const reduced = motion.matches || staticView
    section.toggleAttribute('data-still', reduced)
    if (visible && !document.hidden && !reduced) {
      stop ??= matrixRain(section)
    } else {
      stop?.()
      stop = null
    }
  }
  new IntersectionObserver(([entry]) => {
    visible = entry.isIntersecting
    sync()
  }, {rootMargin: '-65px 0px 0px'}).observe(section)
  document.addEventListener('visibilitychange', sync)
  motion.addEventListener('change', sync)
  sync()
}
