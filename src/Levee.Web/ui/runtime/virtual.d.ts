declare module 'virtual:levee/shared-elements' {
  /** The elements of the app's shared Web projects the web references, by tag, as levee() lists them from the web's build. */
  const elements: Readonly<Record<string, () => Promise<CustomElementConstructor>>>;
  export default elements;
}
