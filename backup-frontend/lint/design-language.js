const RAW_TABLE = new Set(['table', 'thead', 'tbody', 'tfoot', 'tr', 'td', 'th'])
const RAW_CONTROL = new Set(['button', 'input', 'select', 'textarea', 'dialog', 'h1'])
const BASE_NAMES = new Set(['Table', 'Card', 'Button', 'Input', 'Select', 'Textarea', 'Dialog', 'Badge'])
const BASE_UI_IMPORT = '@base-ui/react'

const classText = (value) => {
  if (!value) return ''
  if (value.type === 'Literal') return String(value.value)
  if (value.type === 'JSXExpressionContainer') return classText(value.expression)
  if (value.type === 'TemplateLiteral') return value.quasis.map((q) => q.value.cooked ?? '').join(' ')
  if (value.type === 'CallExpression') return value.arguments.map(classText).join(' ')
  return ''
}

const looksLikeCard = (classes) => {
  const tokens = classes.split(/\s+/).map((t) => t.replace(/^[a-z-]+:/, ''))
  const has = (re) => tokens.some((t) => re.test(t))
  return has(/^bg-card$/) || (has(/^rounded(-|$)/) && has(/^border$/) && has(/^(bg-|shadow)/))
}

const rawTag = {
  meta: { type: 'problem', docs: { description: 'Feature code must use the shared DataTable instead of raw table markup' } },
  create(context) {
    return {
      JSXOpeningElement(node) {
        if (node.name.type === 'JSXIdentifier' && RAW_TABLE.has(node.name.name)) {
          context.report({ node, message: `Raw <${node.name.name}> is not allowed in feature code. Use the shared DataTable.` })
        }
      },
    }
  },
}

const baseControl = {
  meta: { type: 'problem', docs: { description: 'Feature code must import base controls and cards from components/ui' } },
  create(context) {
    const report = (node, message) => context.report({ node, message })
    const checkDeclared = (id) => {
      if (id && id.type === 'Identifier' && BASE_NAMES.has(id.name)) {
        report(id, `Feature code must not define its own ${id.name}. Import it from components/ui.`)
      }
    }
    return {
      JSXOpeningElement(node) {
        if (node.name.type !== 'JSXIdentifier') return
        const name = node.name.name
        if (RAW_CONTROL.has(name)) {
          const hint = name === 'h1' ? 'Use PageHeader from components/ui.' : 'Use the component from components/ui.'
          report(node, `Raw <${name}> is not allowed in feature code. ${hint}`)
          return
        }
        if (name === 'div' || name === 'section' || name === 'article') {
          const attr = node.attributes.find((a) => a.type === 'JSXAttribute' && a.name.name === 'className')
          if (attr && looksLikeCard(classText(attr.value))) {
            report(node, 'Hand-styled card surface. Use Card from components/ui, and only around a real group.')
          }
        }
      },
      FunctionDeclaration: (node) => checkDeclared(node.id),
      VariableDeclarator: (node) => {
        const init = node.init
        if (init && ['ArrowFunctionExpression', 'FunctionExpression', 'CallExpression'].includes(init.type)) checkDeclared(node.id)
      },
      ImportDeclaration(node) {
        if (typeof node.source.value === 'string' && node.source.value.startsWith(BASE_UI_IMPORT)) {
          report(node, 'Import base controls from components/ui, not directly from @base-ui/react.')
        }
      },
    }
  },
}

const EM_DASH = /\u2014|\\u2014|\\u\{2014\}/i
const TOOLING_COMMENT = /^(\/\s*<|\s*(@ts-|oxlint-|eslint-|@vitest|biome-|istanbul |c8 |#__PURE__))/

const noEmDash = {
  meta: { type: 'problem', docs: { description: 'No em dash in string literals, template text, JSX text or identifiers' } },
  create(context) {
    const check = (node, text) => {
      if (EM_DASH.test(text)) context.report({ node, message: 'Em dash is not allowed. Use a hyphen, a comma or a new sentence.' })
    }
    return {
      Literal: (node) => check(node, node.raw ?? String(node.value)),
      TemplateElement: (node) => check(node, node.value.raw ?? ''),
      JSXText: (node) => check(node, node.value),
      Identifier: (node) => check(node, node.name),
    }
  },
}

const noComments = {
  meta: { type: 'problem', docs: { description: 'No code comments except tooling directives' } },
  create(context) {
    return {
      Program() {
        for (const comment of context.sourceCode.getAllComments()) {
          if (TOOLING_COMMENT.test(comment.value)) continue
          context.report({ node: comment, message: 'Code comments are not allowed. Make the code say it.' })
        }
      },
    }
  },
}

export default {
  meta: { name: 'design-language' },
  rules: { 'no-raw-table': rawTag, 'no-base-control': baseControl, 'no-em-dash': noEmDash, 'no-comments': noComments },
}
