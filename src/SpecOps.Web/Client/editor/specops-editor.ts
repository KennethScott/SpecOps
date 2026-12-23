// The code editor (Terminal and script pages): Monaco (ES modules), PowerShell, Python and shell only.
// Loaded on demand from Blazor: import('./lib/editor/specops-editor.js').
import * as monaco from 'monaco-lean';

// Monaco runs its editor services in a web worker, served from this folder (CSP: worker-src 'self').
self.MonacoEnvironment = {
  getWorker: () => new Worker(new URL('./editor.worker.js', import.meta.url)),
};

// Bundled CSS (editor styles and the codicon font) lives next to this module.
const stylesheet = new URL('./specops-editor.css', import.meta.url).href;
if (!document.querySelector(`link[href="${stylesheet}"]`)) {
  document.head.appendChild(Object.assign(document.createElement('link'), { rel: 'stylesheet', href: stylesheet }));
}

// Follow the app's light/dark toggle (specops.ts raises this event). Monaco has one theme for all editors.
window.addEventListener('specops-theme', (event: CustomEvent<ThemeChangeDetail>): void => {
  monaco.editor.setTheme(themeFor(event.detail.dark));
});

const themeFor = (dark: boolean): string => (dark ? 'vs-dark' : 'vs');

/** The handle Blazor holds (as an IJSObjectReference) for an editor created by {@link createEditor}. */
export interface EditorHandle {
  getValue(): string;
  setValue(text: string): void;
  /** 'powershell', 'python' or 'shell'. */
  setLanguage(language: string): void;
  focus(): void;
  dispose(): void;
}

/** .NET methods (on the `dotnet` object) that keyboard shortcuts call. */
export interface EditorShortcuts {
  /** Ctrl/Cmd+Enter. */
  run?: string;
  /** Ctrl/Cmd+S (instead of the browser's "save page"). */
  save?: string;
}

/** Creates an editor in `element`; by default Ctrl/Cmd+Enter calls the .NET method `RunFromShortcut`. */
export function createEditor(
  element: HTMLElement,
  value: string,
  dotnet: DotNetObject,
  shortcuts: EditorShortcuts = { run: 'RunFromShortcut' },
  language = 'powershell',
): EditorHandle {
  const editor = monaco.editor.create(element, {
    value,
    language,
    theme: themeFor(document.documentElement.classList.contains('dark')),
    automaticLayout: true,
    fontSize: 13,
    minimap: { enabled: false },
    scrollBeyondLastLine: false,
  });

  const bind = (key: number, method: string | undefined): void => {
    if (method) {
      editor.addCommand(monaco.KeyMod.CtrlCmd | key, () => {
        void dotnet.invokeMethodAsync(method);
      });
    }
  };
  bind(monaco.KeyCode.Enter, shortcuts.run);
  bind(monaco.KeyCode.KeyS, shortcuts.save);

  return {
    getValue: () => editor.getValue(),
    setValue: (text) => {
      editor.setValue(text);
    },
    setLanguage: (id) => {
      const model = editor.getModel();
      if (model) {
        monaco.editor.setModelLanguage(model, id);
      }
    },
    focus: () => {
      editor.focus();
    },
    dispose: () => {
      editor.dispose();
    },
  };
}

/** The handle Blazor holds for a comparison created by {@link createDiff}. */
export interface DiffHandle {
  show(before: string, after: string, language: string): void;
  dispose(): void;
}

/** Creates a read-only, side-by-side comparison in `element` (one above the other where it's narrow). */
export function createDiff(element: HTMLElement): DiffHandle {
  const diff = monaco.editor.createDiffEditor(element, {
    theme: themeFor(document.documentElement.classList.contains('dark')),
    automaticLayout: true,
    fontSize: 13,
    diffWordWrap: 'on',
    // Long scripts show only what changed, with the rest a click away.
    hideUnchangedRegions: { enabled: true },
    // Indentation matters in Python, so show changes to it.
    ignoreTrimWhitespace: false,
    minimap: { enabled: false },
    originalEditable: false,
    readOnly: true,
    scrollBeyondLastLine: false,
  });
  const clear = (): void => {
    const model = diff.getModel();
    diff.setModel(null);
    model?.original.dispose();
    model?.modified.dispose();
  };

  return {
    show: (before, after, language) => {
      clear();
      diff.setModel({
        original: monaco.editor.createModel(before, language),
        modified: monaco.editor.createModel(after, language),
      });
    },
    dispose: () => {
      clear();
      diff.dispose();
    },
  };
}
