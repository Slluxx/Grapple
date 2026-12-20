// Vue example (Modrinth App is Vue 3).

grapple.domReady(() => {
  const app = grapple.vue.app();
  const root = grapple.vue.root();
  grapple.log("vue app:", !!app, "root component:", root?.type?.name || root?.type || root);
  grapple.log("vue components:", grapple.vue.components().length);

  // Inspect the component stack for a DOM element.
  grapple.vue.inspect(document.querySelector("#app"));

  // Harmony-style hook for a named method (use the real method name).
  // const undo = grapple.vue.hookMethod(root, "setTheme", {
  //   before(args) { grapple.log("theme requested:", args[0]); },
  // });
});

// Vue Router keeps the app alive across route changes; this fires for them.
grapple.onNavigate(({ to }) => {
  grapple.log("vue route:", to);
  const el = document.querySelector("#app");
  grapple.log("component of #app:", grapple.vue.componentOf(el)?.type?.name || null);
});
