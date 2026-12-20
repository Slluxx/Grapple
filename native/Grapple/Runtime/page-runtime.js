/*
 * Grapple page runtime.
 *
 * Injected into every matching page at document-start (before the app's own
 * scripts). It defines `window.grapple`, installs the React/Vue devtools hooks, and
 * then evaluates the user's scripts with `grapple` in scope.
 *
 * The runtime is re-evaluated on hot reload. All mutable state therefore lives
 * in one shared object on `window`, so listeners and route tracking survive
 * re-evaluation without being registered twice.
 */
(function () {
  "use strict";

  var VERSION = "__GRAPPLE_VERSION__";

  var G =
    window.__GRAPPLE_STATE__ ||
    (window.__GRAPPLE_STATE__ = {
      startedAt: now(),
      cleanups: [],
      navigateHandlers: [],
      commitHandlers: [],
      route: location.href,
      reactRoots: new Set(),
      reactHookInstalled: false,
      historyPatched: false,
      hotkeyBound: false,
    });

  function now() {
    try {
      return performance.now();
    } catch (e) {
      return Date.now();
    }
  }

  function safe(fn, label) {
    try {
      return fn();
    } catch (error) {
      console.error("[grapple] error in " + (label || "script"), error);
    }
  }

  function log() {
    var args = Array.prototype.slice.call(arguments);
    args.unshift("%c[grapple]", "color:#7c5cff;font-weight:bold");
    console.log.apply(console, args);
  }

  /* ------------------------------------------------------------------ */
  /* Lifecycle helpers                                                   */
  /* ------------------------------------------------------------------ */

  function early(fn) {
    return safe(fn, "early");
  }

  function domReady(fn) {
    if (document.readyState !== "loading") return safe(fn, "domReady");
    var handler = function () {
      document.removeEventListener("DOMContentLoaded", handler);
      safe(fn, "domReady");
    };
    document.addEventListener("DOMContentLoaded", handler);
    G.cleanups.push(function () {
      document.removeEventListener("DOMContentLoaded", handler);
    });
  }

  function onLoad(fn) {
    if (document.readyState === "complete") return safe(fn, "load");
    window.addEventListener("load", fn, { once: true });
    G.cleanups.push(function () {
      window.removeEventListener("load", fn);
    });
  }

  function patchHistory() {
    if (G.historyPatched) return;
    G.historyPatched = true;
    var wrap = function (name) {
      var original = history[name];
      if (typeof original !== "function") return;
      history[name] = function () {
        var result = original.apply(this, arguments);
        checkRoute();
        return result;
      };
    };
    wrap("pushState");
    wrap("replaceState");
    window.addEventListener("popstate", checkRoute);
    window.addEventListener("hashchange", checkRoute);
  }

  function checkRoute() {
    var next = location.href;
    if (next === G.route) return;
    var previous = G.route;
    G.route = next;
    var handlers = G.navigateHandlers.slice();
    for (var i = 0; i < handlers.length; i++) {
      (function (handler) {
        safe(function () {
          return handler({ from: previous, to: next });
        }, "onNavigate");
      })(handlers[i]);
    }
  }

  function onNavigate(fn) {
    patchHistory();
    G.navigateHandlers.push(fn);
  }

  /* ------------------------------------------------------------------ */
  /* DOM helpers                                                         */
  /* ------------------------------------------------------------------ */

  function when(target, fn, options) {
    options = options || {};
    var timeout = options.timeout == null ? 0 : options.timeout;
    var test =
      typeof target === "string"
        ? function () {
            return document.querySelector(target);
          }
        : target;
    var deadline = timeout ? now() + timeout : 0;
    var observer = new MutationObserver(function () {
      check();
    });
    var timer = null;

    function finish() {
      observer.disconnect();
      if (timer) clearInterval(timer);
    }

    function check() {
      var value;
      try {
        value = test();
      } catch (e) {
        value = null;
      }
      if (value) {
        finish();
        safe(function () {
          return fn(value);
        }, "when");
        return true;
      }
      if (deadline && now() > deadline) {
        finish();
        if (options.onTimeout) safe(options.onTimeout, "when:onTimeout");
      }
      return false;
    }

    observer.observe(document, { childList: true, subtree: true, attributes: true });
    if (timeout) timer = setInterval(check, Math.min(250, timeout));
    check();
    G.cleanups.push(finish);
  }

  function css(text) {
    var apply = function () {
      var style = document.createElement("style");
      style.setAttribute("data-grapple", "");
      style.textContent = text;
      (document.head || document.documentElement).appendChild(style);
    };
    if (document.head) apply();
    else when("head", apply, { timeout: 15000 });
  }

  function injectScript(src) {
    var script = document.createElement("script");
    script.src = src;
    script.async = false;
    (document.head || document.documentElement).appendChild(script);
  }

  function query(selector, root) {
    return (root || document).querySelector(selector);
  }

  function queryAll(selector, root) {
    return Array.prototype.slice.call((root || document).querySelectorAll(selector));
  }

  /* ------------------------------------------------------------------ */
  /* React                                                               */
  /* ------------------------------------------------------------------ */

  function captureRoot(root) {
    if (!root) return;
    if (G.reactRoots.size > 100) G.reactRoots.clear();
    G.reactRoots.add(root);
    var handlers = G.commitHandlers.slice();
    for (var i = 0; i < handlers.length; i++) {
      (function (handler) {
        safe(function () {
          return handler(root);
        }, "react.onCommit");
      })(handlers[i]);
    }
  }

  function installReactHook() {
    if (G.reactHookInstalled) return;
    var hook = window.__REACT_DEVTOOLS_GLOBAL_HOOK__;
    if (hook && hook.__grappleWrapped) {
      G.reactHookInstalled = true;
      return;
    }
    if (!hook) {
      var nextId = 0;
      hook = {
        renderers: new Map(),
        supportsFiber: true,
        inject: function (renderer) {
          var id = nextId++;
          hook.renderers.set(id, renderer);
          return id;
        },
        onCommitFiberRoot: function (_id, root) {
          captureRoot(root);
        },
        onCommitFiberUnmount: function () {},
        onPostCommitFiberRoot: function () {},
        onScheduleFiberRoot: function () {},
        checkDCE: function () {},
        __grappleWrapped: true,
      };
    } else {
      var original = hook.onCommitFiberRoot;
      hook.onCommitFiberRoot = function (id, root) {
        captureRoot(root);
        if (original) return original.apply(this, arguments);
      };
      hook.__grappleWrapped = true;
    }
    window.__REACT_DEVTOOLS_GLOBAL_HOOK__ = hook;
    G.reactHookInstalled = true;
  }

  function fiberKey(node) {
    var keys = Object.keys(node || {});
    for (var i = 0; i < keys.length; i++) {
      var key = keys[i];
      if (key.indexOf("__reactFiber$") === 0 || key.indexOf("__reactInternalInstance$") === 0) {
        return node[key];
      }
    }
    return null;
  }

  function componentName(fiber) {
    if (!fiber) return null;
    var type = fiber.type || fiber.elementType;
    if (typeof type === "string") return type;
    if (typeof type === "function") return type.displayName || type.name || null;
    if (type && typeof type === "object") {
      var render = type.render;
      return type.displayName || (render && (render.displayName || render.name)) || null;
    }
    return null;
  }

  function walkFibers(root, visitor) {
    var stack = [root];
    var guard = 0;
    while (stack.length && guard++ < 200000) {
      var fiber = stack.pop();
      if (!fiber) continue;
      if (visitor(fiber) === false) return;
      if (fiber.sibling) stack.push(fiber.sibling);
      if (fiber.child) stack.push(fiber.child);
    }
  }

  var react = {
    install: installReactHook,
    roots: function () {
      return Array.from(G.reactRoots);
    },
    onCommit: function (fn) {
      installReactHook();
      G.commitHandlers.push(fn);
    },
    fiberOf: function (node) {
      return node ? fiberKey(node) : null;
    },
    componentName: componentName,
    find: function (predicate) {
      var found = [];
      var match =
        typeof predicate === "string"
          ? function (fiber) {
              return componentName(fiber) === predicate;
            }
          : predicate;
      react.roots().forEach(function (root) {
        walkFibers(root.current, function (fiber) {
          if (match(fiber)) found.push(fiber);
        });
      });
      return found;
    },
    findFirst: function (predicate) {
      return react.find(predicate)[0] || null;
    },
    propsOf: function (fiber) {
      return fiber && fiber.memoizedProps;
    },
    stateOf: function (fiber) {
      return fiber && fiber.memoizedState;
    },
  };

  /* ------------------------------------------------------------------ */
  /* Vue                                                                 */
  /* ------------------------------------------------------------------ */

  function vueApps() {
    var apps = [];
    var push = function (app) {
      if (app && apps.indexOf(app) === -1) apps.push(app);
    };
    try {
      var nodes = document.querySelectorAll("[data-v-app], #app, body *");
      for (var i = 0; i < nodes.length; i++) {
        push(nodes[i].__vue_app__);
        push(nodes[i].__vue);
      }
    } catch (e) {
      /* ignore */
    }
    return apps;
  }

  function vueAppRoot(app) {
    if (!app) return null;
    if (app._instance) return app._instance;
    var container = app._container;
    if (!container) return null;
    if (container.__vueParentComponent) return container.__vueParentComponent;
    if (container._vnode) return container._vnode.component || container._vnode;
    return null;
  }

  function vnodeChildren(vnode) {
    var out = [];
    var add = function (value) {
      if (!value) return;
      if (Array.isArray(value)) {
        for (var i = 0; i < value.length; i++) add(value[i]);
        return;
      }
      if (typeof value === "object" && value.__v_isVNode) out.push(value);
    };
    if (!vnode || typeof vnode !== "object") return out;
    if (vnode.suspense) {
      add(vnode.suspense.activeBranch);
      add(vnode.suspense.pendingBranch);
    }
    add(vnode.children);
    add(vnode.dynamicChildren);
    add(vnode.ssContent);
    return out;
  }

  function vnodeContains(vnode, node) {
    var el = vnode && vnode.el;
    if (!el) return true;
    if (el === node) return true;
    if (el.nodeType === 1 && el.contains) return el.contains(node);
    // Fragment/text anchors and comment anchors (teleport, suspense) cannot
    // decide on their own: descend and let the element children decide.
    return true;
  }

  function findVueComponent(vnode, node, depth, seen) {
    if (!vnode || typeof vnode !== "object" || (depth || 0) > 200) return null;
    seen = seen || new Set();
    if (seen.has(vnode)) return null;
    seen.add(vnode);
    if (seen.size > 20000) return null;
    if (!vnodeContains(vnode, node)) return null;
    if (vnode.component) {
      var deeper = findVueComponent(vnode.component.subTree, node, (depth || 0) + 1, seen);
      return deeper || vnode.component;
    }
    var children = vnodeChildren(vnode);
    for (var i = 0; i < children.length; i++) {
      var found = findVueComponent(children[i], node, (depth || 0) + 1, seen);
      if (found) return found;
    }
    return null;
  }

  function vueFindInstance(instance, node) {
    if (!instance) return null;
    var found = instance.subTree ? findVueComponent(instance.subTree, node, 0) : null;
    if (found) return found;
    var el = instance.subTree && instance.subTree.el;
    if (el && el.nodeType === 1 && (el === node || el.contains(node))) return instance;
    // Multi-root apps use a fragment whose `el` is an anchor text node; fall
    // back to the app container so any node inside the app at least resolves
    // to the root instance.
    var app = instance.appContext && instance.appContext.app;
    var container = app && app._container;
    if (container && container.contains && container.contains(node)) return instance;
    return null;
  }

  function vueAsNode(value) {
    if (typeof value === "string") {
      try {
        return document.querySelector(value);
      } catch (e) {
        return null;
      }
    }
    return value || null;
  }

  function vueComponentOf(node) {
    node = vueAsNode(node);
    if (!node) return null;
    var current = node;
    while (current) {
      if (current.__vueParentComponent) return current.__vueParentComponent;
      if (current.__vue__) return current.__vue__;
      current = current.parentElement;
    }
    var apps = vueApps();
    for (var i = 0; i < apps.length; i++) {
      var match = vueFindInstance(vueAppRoot(apps[i]), node);
      if (match) return match;
    }
    return null;
  }

  function vueRoots() {
    var roots = [];
    var apps = vueApps();
    for (var i = 0; i < apps.length; i++) {
      var root = vueAppRoot(apps[i]);
      if (root && roots.indexOf(root) === -1) roots.push(root);
    }
    return roots;
  }

  function vueComponentName(vm) {
    if (!vm) return "";
    var type = vm.type;
    var name = "";
    if (typeof type === "string") name = type;
    else if (type) name = type.__name || type.name || type.displayName || "";
    if (!name && type && type.__file) {
      name = String(type.__file)
        .replace(/^.*[\\/]/, "")
        .replace(/\.[^.]+$/, "");
    }
    if (!name && type && type.__scopeId) {
      name = String(type.__scopeId).replace(/^data-v-/, "Scope ");
    }
    if (!name) name = "Anonymous#" + vm.uid;
    return name;
  }

  function vueChain(vm) {
    var out = [];
    for (var current = vm; current; current = current.parent) out.push(current);
    return out;
  }

  function vuePath(vm) {
    var chain = vueChain(vm);
    var names = [];
    for (var i = chain.length - 1; i >= 0; i--) {
      names.push(vueComponentName(chain[i]));
    }
    return names.join(" > ");
  }

  function vueMatch(vm, matcher) {
    if (matcher == null) return true;
    if (typeof matcher === "function") return !!matcher(vm);
    var needle = String(matcher).toLowerCase();
    if (!needle) return true;
    if (vueComponentName(vm).toLowerCase().indexOf(needle) !== -1) return true;
    var file = vm && vm.type && vm.type.__file;
    return !!(file && String(file).toLowerCase().indexOf(needle) !== -1);
  }

  function vueChildren(vm) {
    var out = [];
    if (!vm || !vm.subTree) return out;
    var visit = function (vnode) {
      if (!vnode || typeof vnode !== "object") return;
      if (vnode.component) {
        out.push(vnode.component);
        return;
      }
      var children = vnodeChildren(vnode);
      for (var i = 0; i < children.length; i++) visit(children[i]);
    };
    visit(vm.subTree);
    return out;
  }

  function vueComponents(vm) {
    var out = [];
    var seen = new Set();
    var visit = function (current) {
      if (!current || seen.has(current)) return;
      seen.add(current);
      out.push(current);
      var children = vueChildren(current);
      for (var i = 0; i < children.length; i++) visit(children[i]);
    };
    if (vm) {
      visit(vm);
    } else {
      var roots = vueRoots();
      for (var i = 0; i < roots.length; i++) visit(roots[i]);
    }
    return out;
  }

  function vueFind(matcher) {
    var all = vueComponents();
    if (matcher == null) return all;
    var out = [];
    for (var i = 0; i < all.length; i++) {
      if (vueMatch(all[i], matcher)) out.push(all[i]);
    }
    return out;
  }

  function vueFindOne(matcher) {
    return vueFind(matcher)[0] || null;
  }

  function vueClosest(node, matcher) {
    var vm = vueComponentOf(node);
    while (vm) {
      if (vueMatch(vm, matcher)) return vm;
      vm = vm.parent;
    }
    return null;
  }

  function vueUp(vm, matcher) {
    var current = vm && vm.parent;
    while (current) {
      if (!matcher || vueMatch(current, matcher)) return current;
      current = current.parent;
    }
    return null;
  }

  function vueProps(vm) {
    return (vm && vm.props) || {};
  }

  function vueState(vm) {
    var out = {};
    var add = function (source) {
      if (!source) return;
      var keys = Object.keys(source);
      for (var i = 0; i < keys.length; i++) {
        var key = keys[i];
        if (key.charAt(0) === "_") continue;
        var value = source[key];
        if (typeof value !== "function") out[key] = value;
      }
    };
    add(vm && vm.setupState);
    add(vm && vm.data);
    return out;
  }

  function vueMethods(vm) {
    var out = {};
    var add = function (source) {
      if (!source) return;
      var keys = Object.keys(source);
      for (var i = 0; i < keys.length; i++) {
        var key = keys[i];
        if (key.charAt(0) === "_" || key.charAt(0) === "$") continue;
        if (typeof source[key] === "function" && !out[key]) out[key] = source[key];
      }
    };
    add(vm && vm.setupState);
    add(vm && vm.ctx);
    add(vm && vm.exposed);
    if (vm && vm.type && vm.type.methods) add(vm.type.methods);
    return out;
  }

  function vueGetOne(vm, key) {
    if (!vm) return undefined;
    var proxy = vm.proxy;
    if (proxy && key in proxy) return proxy[key];
    var sources = [vm.setupState, vm.data, vm.props, vm.ctx];
    for (var i = 0; i < sources.length; i++) {
      if (sources[i] && key in sources[i]) return sources[i][key];
    }
    return undefined;
  }

  function vueGet(vm, path) {
    if (!vm) return undefined;
    var parts = String(path).split(".");
    var value = vueGetOne(vm, parts[0]);
    for (var i = 1; i < parts.length; i++) {
      if (value == null) return undefined;
      value = value[parts[i]];
    }
    return value;
  }

  function vueSet(vm, path, value) {
    if (!vm) return value;
    var parts = String(path).split(".");
    if (parts.length > 1) {
      var parent = vueGet(vm, parts.slice(0, -1).join("."));
      if (parent && typeof parent === "object") {
        parent[parts[parts.length - 1]] = value;
      }
      return value;
    }
    var key = parts[0];
    if (vm.setupState && key in vm.setupState) {
      vm.setupState[key] = value;
      return value;
    }
    if (vm.data && key in vm.data) {
      vm.data[key] = value;
      return value;
    }
    if (vm.proxy) {
      vm.proxy[key] = value;
      return value;
    }
    if (vm.ctx) {
      vm.ctx[key] = value;
      return value;
    }
    if (vm.props) vm.props[key] = value;
    return value;
  }

  function vueWatch(vm, source, callback, options) {
    if (!vm) throw new Error("[grapple.vue] watch: no component");
    if (typeof source === "string") {
      source = function () {
        return vueGet(vm, source);
      };
    }
    var proxy = vm.proxy;
    var watcher = proxy && proxy.$watch;
    if (typeof watcher !== "function" && vm.ctx) watcher = vm.ctx.$watch;
    if (typeof watcher !== "function") {
      throw new Error("[grapple.vue] watch: this component has no $watch");
    }
    return watcher.call(proxy || vm.ctx, source, callback, options);
  }

  function vueNextTick(vm) {
    var proxy = vm && vm.proxy;
    if (proxy && typeof proxy.$nextTick === "function") return proxy.$nextTick();
    return Promise.resolve();
  }

  function vueGlobal(vm) {
    var appContext = vm && vm.appContext;
    return (appContext && appContext.config && appContext.config.globalProperties) || {};
  }

  function vueRouter(vm) {
    var global = vueGlobal(vm);
    return global.$router || (vm && vm.proxy && vm.proxy.$router) || null;
  }

  function vueStore(vm) {
    var global = vueGlobal(vm);
    return global.$store || (vm && vm.proxy && vm.proxy.$store) || null;
  }

  function vuePinia(vm) {
    var global = vueGlobal(vm);
    return global.$pinia || (vm && vm.proxy && vm.proxy.$pinia) || null;
  }

  function vueProvides(vm) {
    return (vm && vm.provides) || (vm && vm.appContext && vm.appContext.provides) || {};
  }

  function vueInject(vm, key) {
    var provides = vueProvides(vm);
    if (key in provides) return provides[key];
    if (typeof key === "string") {
      var symbols = Object.getOwnPropertySymbols(provides);
      for (var i = 0; i < symbols.length; i++) {
        var symbol = symbols[i];
        if (String(symbol.description || symbol) === key) return provides[symbol];
      }
    }
    return undefined;
  }

  function vueEventProp(name) {
    var text = String(name);
    if (/^on[A-Z:]/.test(text)) return text;
    return "on" + text.charAt(0).toUpperCase() + text.slice(1);
  }

  function vueEventName(prop) {
    var text = String(prop);
    if (text.slice(0, 2) !== "on") return text;
    var name = text.slice(2);
    return name.charAt(0).toLowerCase() + name.slice(1);
  }

  function vueAddListener(out, name, value) {
    if (Array.isArray(value)) {
      for (var i = 0; i < value.length; i++) vueAddListener(out, name, value[i]);
      return;
    }
    if (typeof value !== "function") return;
    if (!out[name]) out[name] = [];
    if (out[name].indexOf(value) === -1) out[name].push(value);
  }

  function vueListeners(target) {
    var out = {};
    if (!target) return out;
    if (target._vei) {
      var types = Object.keys(target._vei);
      for (var i = 0; i < types.length; i++) {
        var invoker = target._vei[types[i]];
        if (invoker && invoker.value) vueAddListener(out, types[i], invoker.value);
      }
    }
    var vnodes = [];
    if (target.__v_isVNode) vnodes = [target];
    else if (target.vnode) vnodes = [target.vnode];
    else vnodes = vueVNodePath(target);
    for (var j = 0; j < vnodes.length; j++) {
      var props = vnodes[j] && vnodes[j].props;
      if (!props) continue;
      var keys = Object.keys(props);
      for (var k = 0; k < keys.length; k++) {
        if (/^on[A-Z:]/.test(keys[k])) {
          vueAddListener(out, vueEventName(keys[k]), props[keys[k]]);
        }
      }
    }
    return out;
  }

  function findVNodePath(vnode, node, depth, path, seen) {
    if (!vnode || typeof vnode !== "object" || (depth || 0) > 200) return false;
    if (!vnodeContains(vnode, node)) return false;
    if (seen.has(vnode)) return false;
    seen.add(vnode);
    if (seen.size > 20000) return false;
    path.push(vnode);
    if (
      vnode.component &&
      findVNodePath(vnode.component.subTree, node, (depth || 0) + 1, path, seen)
    ) {
      return true;
    }
    var children = vnodeChildren(vnode);
    for (var i = 0; i < children.length; i++) {
      if (findVNodePath(children[i], node, (depth || 0) + 1, path, seen)) return true;
    }
    if (vnode.el === node) return true;
    path.pop();
    return false;
  }

  function vueVNodePath(node) {
    node = vueAsNode(node);
    if (!node) return [];
    var roots = vueRoots();
    for (var i = 0; i < roots.length; i++) {
      var root = roots[i];
      if (!root || !root.subTree) continue;
      var path = [];
      if (findVNodePath(root.subTree, node, 0, path, new Set())) return path;
    }
    return [];
  }

  function vueVNodeOf(node) {
    var path = vueVNodePath(node);
    return path.length ? path[path.length - 1] : null;
  }

  function findVNodeProp(target, prop) {
    if (!target) return null;
    var matches = function (value) {
      return typeof value === "function" || Array.isArray(value);
    };
    if (target.__v_isVNode) {
      return target.props && matches(target.props[prop]) ? target : null;
    }
    if (target.vnode) {
      var own = target.vnode;
      if (own.props && matches(own.props[prop])) return own;
    }
    var path = vueVNodePath(target);
    for (var i = path.length - 1; i >= 0; i--) {
      var vnode = path[i];
      if (vnode.props && matches(vnode.props[prop])) return vnode;
    }
    return null;
  }

  function vueHookValue(value, hooks) {
    if (Array.isArray(value)) {
      var out = [];
      for (var i = 0; i < value.length; i++) out.push(vueMakeHook(value[i], hooks));
      return out;
    }
    return vueMakeHook(value, hooks);
  }

  function vueMakeHook(original, hooks) {
    hooks = hooks || {};
    if (typeof hooks === "function") hooks = { after: hooks };
    var wrapped = function () {
      var args = Array.prototype.slice.call(arguments);
      if (hooks.before) {
        var skipped = hooks.before.call(this, args, this);
        if (skipped === false) return undefined;
      }
      var result;
      try {
        result = original.apply(this, args);
      } catch (error) {
        if (hooks.error) hooks.error.call(this, error, args, this);
        throw error;
      }
      if (result && typeof result.then === "function") {
        var self = this;
        return result.then(
          function (value) {
            if (hooks.after) {
              var replacement = hooks.after.call(self, value, args, self);
              if (replacement !== undefined) return replacement;
            }
            return value;
          },
          function (error) {
            if (hooks.error) hooks.error.call(self, error, args, self);
            throw error;
          }
        );
      }
      if (hooks.after) {
        var replacement = hooks.after.call(this, result, args, this);
        if (replacement !== undefined) return replacement;
      }
      return result;
    };
    wrapped.__grappleOriginal = original;
    return wrapped;
  }

  function vueHook(target, name, hooks) {
    if (!target) throw new Error("[grapple.vue] hook: no target");
    var original = target[name];
    if (typeof original !== "function") {
      throw new Error("[grapple.vue] hook: " + name + " is not a function");
    }
    var wrapped = vueMakeHook(original, hooks);
    target[name] = wrapped;
    return function () {
      if (target[name] === wrapped) target[name] = original;
    };
  }

  function vueHookMethod(vm, name, hooks) {
    var sources = [vm && vm.setupState, vm && vm.ctx, vm && vm.exposed, vm && vm.data];
    for (var i = 0; i < sources.length; i++) {
      if (sources[i] && typeof sources[i][name] === "function") {
        return vueHook(sources[i], name, hooks);
      }
    }
    if (vm && vm.type && vm.type.methods && typeof vm.type.methods[name] === "function") {
      return vueHook(vm.type.methods, name, hooks);
    }
    if (vm && vm.proxy && typeof vm.proxy[name] === "function") {
      return vueHook(vm.proxy, name, hooks);
    }
    throw new Error("[grapple.vue] hookMethod: " + name + " not found");
  }

  function vueHookProp(target, prop, hooks) {
    var vnode = findVNodeProp(target, prop);
    if (!vnode) throw new Error("[grapple.vue] hookProp: " + prop + " not found");
    var original = vnode.props[prop];
    var wrapped = vueHookValue(original, hooks);
    vnode.props[prop] = wrapped;
    return function () {
      if (vnode.props[prop] === wrapped) vnode.props[prop] = original;
    };
  }

  function vueHookEvent(target, event, hooks) {
    var prop = vueEventProp(event);
    var type = vueEventName(prop);
    if (target && target._vei && target._vei[type] && target._vei[type].value) {
      var invoker = target._vei[type];
      var original = invoker.value;
      var wrapped = vueHookValue(original, hooks);
      invoker.value = wrapped;
      return function () {
        if (invoker.value === wrapped) invoker.value = original;
      };
    }
    return vueHookProp(target, prop, hooks);
  }

  function vueOwnerOf(node, event) {
    var prop = vueEventProp(event);
    var vm = vueComponentOf(node);
    while (vm) {
      var props = vm.vnode && vm.vnode.props;
      if (props && (typeof props[prop] === "function" || Array.isArray(props[prop]))) {
        return vm;
      }
      vm = vm.parent;
    }
    return null;
  }

  function vueDescribe(vm) {
    return {
      uid: vm.uid,
      name: vueComponentName(vm),
      path: vuePath(vm),
      props: Object.keys(vm.props || {}),
      state: Object.keys(vueState(vm)),
      methods: Object.keys(vueMethods(vm)),
      listeners: Object.keys(vueListeners(vm)),
      parent: vm.parent ? vueComponentName(vm.parent) : null,
    };
  }

  function vueInspect(target) {
    var vm = target && target.vnode ? target : vueComponentOf(target);
    if (!vm) {
      log("[vue] no component found");
      return null;
    }
    var chain = vueChain(vm);
    var rows = [];
    for (var i = chain.length - 1; i >= 0; i--) rows.push(vueDescribe(chain[i]));
    if (console.table) console.table(rows);
    else console.log(rows);
    console.log("[grapple.vue] component:", vm);
    return vm;
  }

  var vue = {
    apps: vueApps,
    app: function () {
      return vueApps()[0] || null;
    },
    roots: vueRoots,
    root: function () {
      return vueRoots()[0] || null;
    },
    componentOf: vueComponentOf,
    closest: vueClosest,
    up: vueUp,
    chain: vueChain,
    path: vuePath,
    name: vueComponentName,
    find: vueFind,
    findOne: vueFindOne,
    children: vueChildren,
    components: vueComponents,
    props: vueProps,
    state: vueState,
    methods: vueMethods,
    listeners: vueListeners,
    get: vueGet,
    set: vueSet,
    watch: vueWatch,
    nextTick: vueNextTick,
    hook: vueHook,
    hookMethod: vueHookMethod,
    hookProp: vueHookProp,
    hookEvent: vueHookEvent,
    ownerOf: vueOwnerOf,
    vnodeOf: vueVNodeOf,
    vnodePath: vueVNodePath,
    describe: vueDescribe,
    inspect: vueInspect,
    router: vueRouter,
    store: vueStore,
    pinia: vuePinia,
    global: vueGlobal,
    provides: vueProvides,
    inject: vueInject,
  };

  /* ------------------------------------------------------------------ */
  /* DevTools                                                            */
  /* ------------------------------------------------------------------ */

  function openDevTools() {
    if (typeof window.__grappleDevTools === "function") {
      try {
        window.__grappleDevTools("");
        return true;
      } catch (e) {
        /* ignore */
      }
    }
    log("DevTools bridge not available (is the Grapple host running?)");
    return false;
  }

  function bindHotkey(enabled) {
    if (!enabled || G.hotkeyBound) return;
    G.hotkeyBound = true;
    document.addEventListener(
      "keydown",
      function (event) {
        if (event.key === "F12") {
          event.preventDefault();
          event.stopPropagation();
          openDevTools();
        }
      },
      true
    );
  }

  /* ------------------------------------------------------------------ */
  /* Public API                                                          */
  /* ------------------------------------------------------------------ */

  function globToRegExp(pattern) {
    var escaped = String(pattern)
      .split("*")
      .map(function (part) {
        return part.replace(/[.+?^${}()|[\]\\]/g, "\\$&");
      })
      .join(".*");
    return new RegExp("^" + escaped + "$", "i");
  }

  function matches(include, exclude) {
    var href = location.href;
    var included = (include || []).some(function (pattern) {
      return globToRegExp(pattern).test(href);
    });
    var excluded = (exclude || []).some(function (pattern) {
      return globToRegExp(pattern).test(href);
    });
    return included && !excluded;
  }

  function runScripts(payload) {
    for (var i = 0; i < G.cleanups.length; i++) {
      safe(G.cleanups[i], "cleanup");
    }
    G.cleanups = [];
    // Listeners registered by the previous script generation are dropped so a
    // hot reload does not double-fire them.
    G.navigateHandlers = [];
    G.commitHandlers = [];
    var scripts = payload.scripts || [];
    for (var j = 0; j < scripts.length; j++) {
      var script = scripts[j];
      try {
        // eslint-disable-next-line no-new-func
        var fn = new Function("grapple", script.code + "\n//# sourceURL=grapple://" + script.name);
        fn(grapple);
      } catch (error) {
        console.error("[grapple] failed to run " + script.name, error);
      }
    }
  }

  var grapple = {
    version: VERSION,
    startedAt: G.startedAt,
    early: early,
    domReady: domReady,
    load: onLoad,
    onNavigate: onNavigate,
    when: when,
    css: css,
    injectScript: injectScript,
    q: query,
    qa: queryAll,
    log: log,
    devtools: openDevTools,
    react: react,
    vue: vue,
    onCleanup: function (fn) {
      G.cleanups.push(fn);
    },
  };

  window.grapple = grapple;

  window.__grappleBootstrap = function (payload) {
    if (!payload) return grapple;
    var config = payload.config || {};
    bindHotkey(config.f12 !== false);
    installReactHook();
    patchHistory();
    if (matches(config.match, config.exclude)) runScripts(payload);
    return grapple;
  };
})();
