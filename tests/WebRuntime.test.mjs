// Run with node --test tests/WebRuntime.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

test('wallpaper frame ordering, cancellation, FPS limit and pause', () => {
  const source = readFileSync(new URL('../src/WebRenderer.cs', import.meta.url), 'utf8');
  const script = source.match(/const string Script = """([\s\S]*?)""";/)[1];
  let next, handle = 0;
  const window = {
    requestAnimationFrame(fn) { next = fn; return ++handle; },
    cancelAnimationFrame(id) { if (id === handle) next = undefined; }
  };
  const document = {
    querySelectorAll: () => [],
    createElement: () => ({ remove() {} }),
    head: { append() {} }
  };
  runInNewContext(script, { window, document });
  const frame = time => {
    const fn = next;
    next = undefined;
    fn(time);
  };
  const calls = [];
  window.__lwwSetState(false, 30, true);
  window.requestAnimationFrame(() => {
    calls.push('first');
    window.cancelAnimationFrame(cancelled);
    window.requestAnimationFrame(() => calls.push('next'));
  });
  const cancelled = window.requestAnimationFrame(() => calls.push('cancelled'));
  window.requestAnimationFrame(() => calls.push('second'));
  frame(100);
  assert.deepEqual(calls, ['first', 'second']);
  frame(116);
  assert.deepEqual(calls, ['first', 'second']);
  window.__lwwSetState(true, 30, true);
  assert.equal(next, undefined);
  window.__lwwSetState(false, 30, true);
  frame(134);
  assert.deepEqual(calls, ['first', 'second', 'next']);
  assert.equal(next, undefined);
});
