const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const test = require('node:test');

function createPlayer(search = '?video=example') {
  const source = readFileSync(join(__dirname, '../WpfApp1/Assets/YouTubePlayer.html'), 'utf8').match(/<script>([\s\S]*?)<\/script>/)[1];
  const callbacks = [];
  const seeks = [];
  let position = 10;
  let playing = false;
  let ready;
  let fail;
  const messages = [];
  const intervals = [];
  const sizes = [];
  const listeners = {};
  let configuration;
  const player = {
    getCurrentTime: () => position,
    getDuration: () => 600,
    getPlayerState: () => playing ? 1 : 2,
    seekTo: target => { position = target; seeks.push(target); },
    playVideo: () => { playing = true; },
    pauseVideo: () => { playing = false; },
    stopVideo: () => { playing = false; },
    mute: () => {},
    setSize: (width, height) => sizes.push([width, height])
  };
  const window = {
    location: { search, origin: 'https://gopresenter.local' },
    chrome: { webview: { postMessage: message => messages.push(message) } },
    innerWidth: 1920, innerHeight: 1080, devicePixelRatio: 1,
    addEventListener: (name, handler) => { listeners[name] = handler; }
  };
  const document = { getElementById: () => ({ style: {}, textContent: '' }) };
  const context = vm.createContext({
    window, document, URLSearchParams, setTimeout: callback => callbacks.push(callback), setInterval: (_, duration) => intervals.push(duration),
    requestAnimationFrame: callback => { callback(); return 1; }, cancelAnimationFrame: () => {},
    YT: { Player: function (_, options) {
      configuration = options;
      ready = () => options.events.onReady({ target: player });
      fail = code => options.events.onError({ data: code });
      return player;
    } }
  });
  vm.runInContext(source, context);
  window.onYouTubeIframeAPIReady();
  return { window, player, seeks, callbacks, messages, intervals, sizes, listeners, get configuration() { return configuration; }, ready, fail: code => fail(code), get position() { return position; }, get playing() { return playing; } };
}

test('sync commands survive player loading and preserve paused seek position', () => {
  const harness = createPlayer();
  harness.window.goPresenterSync(42.75, false);
  harness.ready();
  assert.equal(harness.position, 42.75);
  assert.equal(harness.playing, false);
  harness.window.goPresenterControl('play');
  harness.callbacks.forEach(callback => callback());
  assert.equal(harness.position, 42.75);
  assert.equal(harness.playing, true);
});

test('an old delayed resume cannot overwrite a newer seek', () => {
  const harness = createPlayer();
  harness.ready();
  harness.window.goPresenterControl('pause');
  harness.window.goPresenterControl('play');
  harness.window.goPresenterSync(150.5, true);
  harness.callbacks.forEach(callback => callback());
  assert.equal(harness.position, 150.5);
  assert.equal(harness.playing, true);
});

test('an unplayable video reports an error to the output window', () => {
  const harness = createPlayer();
  harness.fail(101);
  assert.equal(harness.messages.at(-1).kind, 'error');
  assert.equal(harness.messages.at(-1).code, 101);
});

test('preview polling is slower while operator commands still respond immediately', () => {
  const preview = createPlayer('?video=example&preview=1');
  const output = createPlayer();
  assert.equal(preview.intervals[0], 1000);
  assert.equal(output.intervals[0], 500);
  preview.ready();
  preview.window.goPresenterSync(75, false);
  assert.equal(preview.position, 75);
  assert.equal(preview.playing, false);
});

test('projection embeds use the actual viewport at startup and after resizing', () => {
  const harness = createPlayer();
  assert.equal(harness.configuration.width, 1920);
  assert.equal(harness.configuration.height, 1080);
  harness.ready();
  assert.deepEqual(harness.sizes.at(-1), [1920, 1080]);
  harness.window.innerWidth = 3840;
  harness.window.innerHeight = 2160;
  harness.listeners.resize();
  assert.deepEqual(harness.sizes.at(-1), [3840, 2160]);
});
