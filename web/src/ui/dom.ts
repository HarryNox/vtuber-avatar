type Child = Node | string | null | undefined | false;
type Props = Record<string, string | number | boolean | EventListener | null | undefined>;

/** 要素を 1 つ作る。on で始まる名前はイベント、真偽値は属性の有無になる。 */
export function h<K extends keyof HTMLElementTagNameMap>(tag: K, props: Props = {}, ...children: Child[]): HTMLElementTagNameMap[K] {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (v === null || v === undefined || v === false) continue;
    if (typeof v === 'function') el.addEventListener(k.slice(2).toLowerCase(), v);
    else el.setAttribute(k, v === true ? '' : String(v));
  }
  el.append(...children.filter((c): c is Node | string => c !== null && c !== undefined && c !== false));
  return el;
}

const PATHS = {
  gear: 'M12 8.5a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7Zm8 3.5-.1-1.3 2-1.5-2-3.4-2.3 1a7.6 7.6 0 0 0-2.3-1.3L15 3h-4l-.4 2.5a7.6 7.6 0 0 0-2.2 1.3l-2.4-1-2 3.4 2 1.5a7.7 7.7 0 0 0 0 2.6l-2 1.5 2 3.4 2.4-1a7.6 7.6 0 0 0 2.2 1.3L11 21h4l.3-2.5a7.6 7.6 0 0 0 2.3-1.3l2.3 1 2-3.4-2-1.5L20 12Z',
  target: 'M12 3v4M12 17v4M3 12h4M17 12h4M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8Z',
  camera: 'M3 7h11v10H3zM14 11l7-4v10l-7-4',
  hide: 'M3 3l18 18M10.6 6.1A9.8 9.8 0 0 1 12 6c5 0 8.500 4 9.500 6a14 14 0 0 1-2.700 3.500M6.200 7.700A14 14 0 0 0 2.500 12c1 2 4.500 6 9.500 6 1.500 0 2.900-.4 4.100-1M9.900 9.900a3 3 0 0 0 4.200 4.200',
  close: 'M6 6l12 12M18 6 6 18',
  fit: 'M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5M9 10h6v4H9z',
  file: 'M6 3h8l4 4v14H6zM14 3v4h4M12 11v6M9 14h6',
} as const;

export function icon(name: keyof typeof PATHS): SVGSVGElement {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS(ns, 'path');
  path.setAttribute('d', PATHS[name]);
  svg.append(path);
  return svg;
}
