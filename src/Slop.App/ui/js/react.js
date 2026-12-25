// The bundled preact has no memo, and long chats need it: only the changed message is drawn again.
import { Component, h } from '../vendor/preact.js';

export * from '../vendor/preact.js';

export function memo(render) {
  return class extends Component {
    shouldComponentUpdate(next) {
      const keys = new Set([...Object.keys(next), ...Object.keys(this.props)]);
      return [...keys].some((key) => next[key] !== this.props[key]);
    }

    render(props) {
      return h(render, props);
    }
  };
}
