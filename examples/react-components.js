// React example (Discord, VS Code, Slack, ...).
//
// Logs every component that matches "Sidebar" once the tree exists and
// highlights the element that belongs to it.

grapple.react.onCommit(() => {
  const [sidebar] = grapple.react.find("Sidebar");
  if (!sidebar) return;
  const node = sidebar.stateNode?.current || sidebar.stateNode;
  if (node?.style) node.style.outline = "2px solid #7c5cff";
});

grapple.when("[class*='sidebar']", () => {
  grapple.log("sidebar mounted; react roots:", grapple.react.roots().length);
});
