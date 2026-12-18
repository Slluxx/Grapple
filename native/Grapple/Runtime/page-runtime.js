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

  function vueComponentOf(node) {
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

  var vue = {
    apps: vueApps,
    app: function () {
      return vueApps()[0] || null;
    },
    componentOf: vueComponentOf,
    root: function () {
      var apps = vueApps();
      for (var i = 0; i < apps.length; i++) {
        var root = vueAppRoot(apps[i]);
        if (root) return root;
      }
      return null;
    },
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
