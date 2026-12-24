# React and Vue helpers

Grapple exposes framework helpers from the `grapple` object inside every injected
page. They are optional: use them for inspection, state changes, event hooks, and
production-build traversal. See [Scripts and the page API](scripts.md) for the rest
of the page API and the [README](../README.md) for setup.

- [React](#react)
- [Vue 3](#vue-3)

---

## React

```js
const stop = grapple.react.onCommit((root) => {
  // after every React render commit; returns an unsubscribe function
});

const roots = grapple.react.roots();                    // all live roots
const [sidebar] = grapple.react.find("Sidebar");        // substring match
const first = grapple.react.findOne("Sidebar");         // first or null
const same = grapple.react.find((fiber) => fiber.key === "sidebar");

console.log(grapple.react.propsOf(sidebar));
console.log(grapple.react.stateOf(sidebar));            // readable hook values
console.log(grapple.react.hooks(sidebar));              // index, type, value, dispatch
console.log(grapple.react.children(sidebar));           // direct child fibers
console.log(grapple.react.path(sidebar));               // "App > Layout > Sidebar"
console.log(grapple.react.describe(sidebar));

// The component behind a DOM node, including a child element inside it.
const fiber = grapple.react.fiberOf(document.querySelector("button"));
console.log(grapple.react.componentName(fiber));
```

`fiberOf` walks up the DOM until it finds a React fiber, so passing an inner
element works. `find` matches a case-insensitive substring of the component name;
use a function for exact or production-safe predicates. `stateOf` returns the
hooks as readable `{ index, type, value }` records instead of React's internal
linked list; `hooks` also exposes a `dispatch` function for state hooks.

## Vue 3

`grapple.vue` is a live view into every Vue 3 app on the page. It reads Vue’s
component instances and vnodes directly, so it does not need Vue DevTools and
does not depend on component names. That makes it usable in production builds,
where `__name` and `__file` are often stripped.

```js
const vm = grapple.vue.componentOf(document.querySelector("#app"));
const root = grapple.vue.root();
```

A **component instance** (`vm`) is the object Vue keeps for a mounted component.
A **vnode** is Vue’s virtual DOM node. Helpers that take a node also accept a CSS
selector string.

### Matchers

`find`, `findOne`, `closest`, and `up` accept a matcher.

| Matcher | Matches |
| --- | --- |
| `undefined`, `null`, or `""` | Every component. |
| String | Case-insensitive substring of `name(vm)` or `vm.type.__file`. |
| Function | `(vm) => boolean`; any truthy value matches. |

With no matcher, `find()` returns every component and `findOne()` returns the
first one found (usually the root). With no matcher, `closest(node)` returns the
component that owns `node`, and `up(vm)` returns the immediate parent.

### Apps and roots

| Helper | Returns |
| --- | --- |
| `grapple.vue.apps()` | Every discovered Vue app object (`__vue_app__` / `__vue`). |
| `grapple.vue.app()` | The first app object, or `null`. |
| `grapple.vue.roots()` | Root component instances for every app. |
| `grapple.vue.root()` | The first root component, or `null`. |
| `grapple.vue.componentOf(node)` | The innermost component that owns a DOM node, or `null`. |
| `grapple.vue.closest(node, matcher?)` | The component at `node`, or its nearest matching ancestor. |
| `grapple.vue.up(vm, matcher?)` | The nearest matching parent; with no matcher, the immediate parent. |
| `grapple.vue.chain(vm)` | `[vm, parent, grandparent, ...]`, nearest first. |
| `grapple.vue.path(vm)` | `"Root > Parent > Current"`, root first. |
| `grapple.vue.name(vm)` | Display name, file name, scope name, or `Anonymous#uid`. |

`app()` returns Vue’s application object. `root()` returns the **component
instance** mounted as that app’s root. Use `root()` for component helpers.

`componentOf` first checks `__vueParentComponent` / `__vue` on the node and its
ancestors, then walks each app’s component tree. It accepts an element or a
selector. It returns `null` when the node is not inside a Vue app.

`name(vm)` uses `type.__name`, `type.name`, or `type.displayName`; then the
basename of `type.__file`; then a `data-v-*` scope ID as `Scope ...`; and finally
`Anonymous#<uid>`. In production, `Anonymous#...` is common.

### Traversal and search

| Helper | Returns |
| --- | --- |
| `grapple.vue.components(vm?)` | All components under `vm`, or under every root when omitted. Includes `vm` itself. |
| `grapple.vue.children(vm)` | Direct child components of `vm`. |
| `grapple.vue.find(matcher?)` | Every matching component under every root, as an array. |
| `grapple.vue.findOne(matcher?)` | The first match, or `null`. |

`children` follows fragments and Suspense branches and returns component
instances only, not every DOM node. `find` scans the component tree, not the DOM,
so it can be expensive in large apps. Cache the result if you call it often.

```js
const buttons = grapple.vue.find((vm) => {
  const props = vm.vnode && vm.vnode.props;
  return props && typeof props["onUpdate:modelValue"] === "function";
});
```

### Props, state, methods, and listeners

| Helper | Returns |
| --- | --- |
| `grapple.vue.props(vm)` | The component’s current props object. |
| `grapple.vue.state(vm)` | Setup state plus `data`, excluding `_` keys and functions. |
| `grapple.vue.methods(vm)` | A map of methods from `setupState`, `ctx`, `exposed`, and `type.methods`. |
| `grapple.vue.listeners(target)` | A map of event name to an array of listener functions. |

`state` merges `vm.setupState` and `vm.data`; `data` wins if both define the same
key. Values are current values, so refs are already unwrapped. The returned
object is a new plain object: changing `state.theme` does not change the
component. Nested objects and arrays are still live reactive values.

`methods` checks `setupState`, `ctx`, `exposed`, and `type.methods`, in that
order, and keeps the first function for each name. Keys starting with `_` or `$`
are skipped.

`listeners` accepts a DOM node, selector, component instance, or vnode. It
combines Vue’s DOM invoker map (`_vei`) with vnode event props and returns names
such as `"click"` and `"update:modelValue"`. Values are arrays, and the same
function is not added twice. Native listeners added with `addEventListener` are
not included.

```js
const listeners = grapple.vue.listeners(button);
// { click: [fn], "update:modelValue": [fn] }
```

### Reading and changing values

| Helper | Behavior |
| --- | --- |
| `grapple.vue.get(vm, path)` | Reads a dot path; returns `undefined` when missing. |
| `grapple.vue.set(vm, path, value)` | Writes a dot path and returns `value`. |
| `grapple.vue.watch(vm, source, callback, options?)` | Watches a dot path or getter; returns Vue’s stop handle. |
| `grapple.vue.nextTick(vm)` | Returns a Promise for the next Vue update. |

`get` checks the component proxy first, then `setupState`, `data`, `props`, and
`ctx`. A nested path uses normal property access after the first segment:

```js
grapple.vue.get(vm, "theme");          // setupState.theme or data.theme
grapple.vue.get(vm, "user.profile");   // nested property
```

`set` writes the final property for a nested path. For a direct key it checks
`setupState`, `data`, the proxy, `ctx`, then `props`. Writing through a reactive
target updates the component. Prefer changing component state over writing props
directly; Vue may warn when a parent owns the prop.

`watch` accepts a dot path or a getter and forwards `options` to `$watch`
(`deep`, `immediate`, and so on). It requires the component proxy (or `ctx`) to
expose `$watch`, and throws if it does not.

```js
const stop = grapple.vue.watch(vm, "theme", (value, oldValue) => {
  grapple.log("theme changed", oldValue, "->", value);
});

grapple.onCleanup(stop);
```

`nextTick` uses `vm.proxy.$nextTick()` when available and otherwise resolves a
Promise. It always returns a Promise, so await it:

```js
grapple.vue.set(vm, "theme", "dark");
await grapple.vue.nextTick(vm);
```

### Hooking functions and listeners

`hook` wraps a function in place, like a prefix/postfix patch:

```js
const undo = grapple.vue.hook(vm.setupState, "setTheme", {
  before(args) {
    grapple.log("before setTheme", args[0]);
    // mutate args, or return false to skip the original
  },
  after(result, args) {
    grapple.log("after setTheme", result);
    // return a value to replace the original result
  },
  error(error, args) {
    grapple.log("setTheme threw", error);
  },
});
```

The hook object supports:

| Hook | Called as | Meaning |
| --- | --- | --- |
| `before` | `before(args)` | Runs before the original; `this` is the call receiver. Return `false` to skip it. |
| `after` | `after(result, args)` | Runs after the original; `this` is the call receiver. A non-`undefined` return replaces the result. |
| `error` | `error(error, args)` | Runs when the original throws; `this` is the call receiver. The error is re-thrown. |

A bare function is treated as `{ after: fn }`. `args` is a real array, so you can
change it before the original runs. Async results are supported: `after` runs
after the Promise resolves and can replace the resolved value.

`hook` returns an undo function. It restores the original only if the method is
still the wrapped version. `hookMethod` finds the function for you:

```js
const undo = grapple.vue.hookMethod(vm, "setTheme", {
  before(args) {
    grapple.log("theme", args[0]);
  },
});

grapple.onCleanup(undo);
```

| Helper | Use |
| --- | --- |
| `grapple.vue.hook(target, name, hooks)` | Wrap `target[name]` directly. |
| `grapple.vue.hookMethod(vm, name, hooks)` | Find a named method on the component first. |
| `grapple.vue.hookProp(target, prop, hooks)` | Wrap an exact vnode prop such as `onUpdate:modelValue`. |
| `grapple.vue.hookEvent(target, event, hooks)` | Normalize an event name, then wrap its Vue listener. |
| `grapple.vue.ownerOf(node, event)` | Find the component that receives a listener for `event`. |

`hookMethod` searches `setupState`, `ctx`, `exposed`, `data`, `type.methods`, and
finally the component proxy. It throws if the name is not a function.

`hookProp` expects the exact vnode prop name. It searches the target vnode, then
the vnode path from the node upward. It accepts a component instance, vnode, DOM
node, or selector. It throws when no function or function array exists for that
prop.

`hookEvent` accepts either `"click"` or `"onClick"`, and either
`"update:modelValue"` or `"onUpdate:modelValue"`. It first checks Vue’s DOM
invoker map (`_vei`), then falls back to `hookProp`. A native DOM listener that
Vue did not install will not be found; use `addEventListener` for those.

All hook helpers return an undo function. Vnode hooks (`hookProp` / `hookEvent`)
apply to the current vnode and may be replaced when Vue re-renders. Method hooks
are more durable; they remain until the component is replaced or the undo runs.
Grapple does not automatically undo hooks on hot reload, so register the undo:

```js
grapple.onCleanup(() => {
  undo();
  stop();
});
```

For a theme button that emits `update:modelValue`, this is usually enough:

```js
const button = document.querySelector("button.preview-radio");
const owner = grapple.vue.ownerOf(button, "update:modelValue");

if (owner) {
  const undo = grapple.vue.hookProp(owner, "onUpdate:modelValue", {
    before(args) {
      grapple.log("theme requested:", args[0]);
    },
  });

  grapple.onCleanup(undo);
}
```

### Vnodes and inspection

| Helper | Returns |
| --- | --- |
| `grapple.vue.vnodeOf(node)` | The deepest vnode for a DOM node, or `null`. |
| `grapple.vue.vnodePath(node)` | The vnode path from the root component’s subtree to the node, or `[]`. |
| `grapple.vue.describe(vm)` | A plain summary object for one component. |
| `grapple.vue.inspect(target)` | Logs the component chain with `console.table` and returns the component. |

`vnodeOf` / `vnodePath` accept a DOM node or selector. The path includes
component wrapper vnodes and element vnodes. `vnodeOf` is the last entry.

`describe(vm)` returns:

```js
{
  uid, name, path,
  props: ["..."],      // keys only
  state: ["..."],      // keys only
  methods: ["..."],    // keys only
  listeners: ["..."],  // keys only
  parent: "Name" | null
}
```

`inspect(target)` accepts a component instance or a DOM node/selector. It prints
the chain from root to component, then logs the component itself. It returns the
component. If nothing is found it logs `[vue] no component found` and returns
`null`.

```js
grapple.vue.inspect(document.querySelector("button.preview-radio"));
grapple.vue.inspect(grapple.vue.findOne("App"));
```

### Router, stores, globals, and provide/inject

| Helper | Returns |
| --- | --- |
| `grapple.vue.router(vm)` | `$router` from global properties or the component proxy, or `null`. |
| `grapple.vue.store(vm)` | Vuex `$store`, or `null`. |
| `grapple.vue.pinia(vm)` | `$pinia`, or `null`. |
| `grapple.vue.global(vm)` | `app.config.globalProperties`, or `{}`. |
| `grapple.vue.provides(vm)` | The component’s provide map, falling back to the app context’s map. |
| `grapple.vue.inject(vm, key)` | Resolves a provided value by key or symbol description. |

`provides` returns the component’s map, which inherits from its parents. String
lookups in `inject` therefore resolve through that chain. For symbols, `inject`
also accepts a string that matches the `description` of an own symbol.

```js
const router = grapple.vue.router(grapple.vue.root());
if (router) router.push("/settings/appearance");

const theme = grapple.vue.inject(vm, "theme");
```

### Production builds and limitations

- Component names are often removed. Prefer predicates that inspect `vnode`,
  `props`, `state`, or `listeners` rather than `find("ComponentName")`.
- `find` string matching checks `name(vm)` and `vm.type.__file`. If both are
  stripped, use a function matcher.
- `state` and `methods` are key/value views, not reactive wrappers. Use `get` /
  `set` or the original component state for writes.
- `listeners` shows Vue-managed listeners and vnode event props, not every native
  listener.
- `hookProp` / `hookEvent` are tied to the current vnode and can disappear after a
  re-render. `hookMethod` is the durable choice for named functions.
- Hooks are not removed automatically on [hot reload](scripts.md#hot-reload). Keep
  the returned undo function and call it from `grapple.onCleanup`.
- Discovery depends on Vue’s normal app markers. Components inside iframes need
  Grapple scripts in that iframe; shadow roots are not traversed by the app scan.
- `find` walks the full component tree. Cache results when polling or running on
  every render.
