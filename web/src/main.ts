import './style.css';
import { App } from './app/app';
import { decodeSettings, loadSettings } from './app/settings';
import { exposeState } from './app/debug';
import { h } from './ui/dom';
import { Ui } from './ui/ui';

const params = new URLSearchParams(location.search);
const container = document.getElementById('app')!;
// OBS のブラウザソース用: 操作を出さず、アバターだけを透過で表示して、すぐにカメラを始める。
const obs = params.has('obs');
const shared = /^#s=(.+)$/.exec(location.hash)?.[1];

function decodeHash(text: string): string {
  try {
    return decodeURIComponent(text);
  } catch {
    return '';
  }
}

try {
  const settings = shared ? decodeSettings(decodeHash(shared)) : loadSettings();
  if (obs) settings.background = 'transparent';
  document.documentElement.classList.toggle('obs', obs);
  const app = new App(settings, new URL('./', location.href.split(/[?#]/)[0]).href, { persist: !obs && !shared, forceMain: params.has('mainthread'), cpu: params.get('cpu') ?? '' });
  new Ui(app, container, obs);
  if (params.has('debug')) exposeState(app);
  app.run();
  const avatarReady = app.loadInitialAvatar();
  if (obs) void app.startCamera().then(() => app.updateMic());
  else void app.preload(avatarReady);
  window.addEventListener('pagehide', () => app.save());
} catch (e) {
  console.error(e);
  const ja = navigator.language.toLowerCase().startsWith('ja');
  container.replaceChildren(h('div', { class: 'fatal', role: 'alert' }, h('h1', {}, 'VTuber Avatar'), h('p', {}, ja
    ? 'このブラウザでは 3D の表示（WebGL2）を使えません。Chrome・Edge・Safari・Firefox の新しい版で開くか、ブラウザの設定でハードウェアアクセラレーションをオンにしてください。'
    : 'This browser cannot show 3D graphics (WebGL2). Use a recent Chrome, Edge, Safari or Firefox, or turn on hardware acceleration in the browser settings.')));
}
