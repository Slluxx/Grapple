// Vue example (Modrinth App is Vue 3).

grapple.domReady(() => {
  const app = grapple.vue.app();
  const root = grapple.vue.root();
  grapple.log("vue app:", !!app, "root component:", root?.type?.name || root?.type || root);
});

// Vue Router keeps the app alive across route changes; this fires for them.
grapple.onNavigate(({ to }) => {
  grapple.log("vue route:", to);
  const el = document.querySelector("#app");
  grapple.log("component of #app:", grapple.vue.componentOf(el)?.type?.name || null);
});
