import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';

// jsdom no dibuja: faltan el tamaño de los elementos y, según la versión, los diálogos.
globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
};
Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get: () => 600 });
if (!HTMLDialogElement.prototype.showModal) {
  HTMLDialogElement.prototype.showModal = function () {
    this.open = true;
  };
  HTMLDialogElement.prototype.close = function () {
    if (this.open) {
      this.open = false;
      setTimeout(() => this.dispatchEvent(new Event('close'))); // Como el navegador, un instante después.
    }
  };
}
afterEach(cleanup);
