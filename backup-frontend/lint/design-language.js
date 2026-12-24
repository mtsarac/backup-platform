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
  if (value.type === 'LogicalExpression') return `${classText(value.left)} ${classText(value.right)}`
  if (value.type === 'ConditionalExpression') return `${classText(value.consequent)} ${classText(value.alternate)}`
  if (value.type === 'ArrayExpression') return value.elements.map(classText).join(' ')
  return ''
}

const classTokens = (node) => {
  const attr = node.attributes?.find((a) => a.type === 'JSXAttribute' && a.name?.name === 'className')
  return classText(attr?.value).split(/\s+/).filter(Boolean).map((t) => t.slice(t.lastIndexOf(':') + 1))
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

const PALETTE_CLASS = /^(?:bg|text|border|ring|outline|from|via|to|fill|stroke|shadow|divide|accent|caret|decoration|placeholder)-(?:(?:black|white)(?:\/\d+)?|(?:red|orange|amber|yellow|lime|green|emerald|teal|cyan|sky|blue|indigo|violet|purple|fuchsia|pink|rose|slate|gray|zinc|neutral|stone)-\d{2,3}(?:\/\d+)?)$/
const LITERAL_COLOR = /(?:#[0-9a-f]{3,8}\b|\b(?:rgb|hsl|oklch|oklab|lab|lch)\()/i
const DECORATIVE = [/^bg-gradient-/, /^bg-linear-/, /^bg-radial(?:-|$)/, /^bg-conic(?:-|$)/, /^bg-\[(?:linear|radial|conic)-gradient/, /^(?:from|via|to)-/, /^backdrop-blur/, /^blur(?:-|$)/, /^drop-shadow/, /^shadow(?!-none)(?:-|$)/]

const classRule = (matches, message) => ({
  meta: { type: 'problem', docs: { description: message } },
  create(context) {
    return {
      JSXOpeningElement(node) {
        if (classTokens(node).some(matches)) context.report({ node, message })
      },
    }
  },
})

const noPaletteClasses = classRule((token) => PALETTE_CLASS.test(token), 'Use a design token class instead of a Tailwind palette class.')

const noDecorativeEffects = classRule((token) => DECORATIVE.some((re) => re.test(token)), 'Gradients, blur and decorative shadows are not allowed. Use a flat token surface.')

const noLiteralColors = {
  meta: { type: 'problem', docs: { description: 'Use design token classes instead of literal colors' } },
  create(context) {
    const report = (node) => context.report({ node, message: 'Literal colors are not allowed. Use a design token.' })
    return {
      JSXOpeningElement(node) {
        if (classTokens(node).some((token) => LITERAL_COLOR.test(token))) report(node)
      },
      JSXAttribute(node) {
        if (node.name?.name !== 'style' || node.value?.type !== 'JSXExpressionContainer') return
        const expression = node.value.expression
        if (expression.type !== 'ObjectExpression') return
        for (const property of expression.properties) {
          if (property.type !== 'Property') continue
          const key = property.key.name ?? property.key.value ?? ''
          if (!/color|background|border|fill|stroke|shadow/i.test(String(key))) continue
          const value = classText(property.value).trim()
          if (!value || /^(?:var\(|inherit$|currentColor$|transparent$|none$)/.test(value)) continue
          if (/^(?:#[0-9a-f]{3,8}|(?:rgb|hsl|oklch|oklab|lab|lch)\(|[a-z]+$)/i.test(value)) report(property)
        }
      },
    }
  },
}

const HAND_FORMAT_METHODS = new Set(['toLocaleString', 'toLocaleDateString', 'toLocaleTimeString', 'toFixed'])

const noHandFormat = {
  meta: { type: 'problem', docs: { description: 'Sizes, dates, durations and percentages must use the shared formatters in src/lib/format.ts' } },
  create(context) {
    const check = (node) => {
      const callee = node.callee
      if (!callee || callee.type !== 'MemberExpression' || callee.computed) return
      const method = callee.property.name ?? callee.property.value
      if (HAND_FORMAT_METHODS.has(method)) {
        context.report({ node, message: 'Hand-made formatting is not allowed. Use the shared formatters in src/lib/format.ts.' })
        return
      }
      if (callee.object.type !== 'Identifier' || callee.object.name !== 'Intl') return
      if (method === 'NumberFormat' || method === 'RelativeTimeFormat') {
        context.report({ node, message: 'Hand-made formatting is not allowed. Use the shared formatters in src/lib/format.ts.' })
        return
      }
      if (method !== 'DateTimeFormat') return
      const options = node.arguments[1]
      if (options?.type !== 'ObjectExpression') return
      const displays = options.properties.some((property) => property.type === 'Property' && ['dateStyle', 'timeStyle'].includes(property.key.name ?? property.key.value))
      if (displays) context.report({ node, message: 'Hand-made date formatting is not allowed. Use the shared formatters in src/lib/format.ts.' })
    }
    return { CallExpression: check, NewExpression: check }
  },
}

const EMOJI = /(\p{Extended_Pictographic}|[\u{1F1E6}-\u{1F1FF}])/u

const noEmoji = {
  meta: { type: 'problem', docs: { description: 'No emoji in string literals, template text or JSX text. Icons come from lucide-react.' } },
  create(context) {
    const check = (node, text) => {
      if (typeof text === 'string' && EMOJI.test(text)) context.report({ node, message: 'Emoji is not allowed. Use a lucide-react icon.' })
    }
    return {
      Literal: (node) => check(node, typeof node.value === 'string' ? node.value : undefined),
      TemplateElement: (node) => check(node, node.value.cooked ?? node.value.raw),
      JSXText: (node) => check(node, node.value),
    }
  },
}

const ALLOWED_ANIMATE = new Set(['animate-spin', 'animate-pulse', 'animate-in', 'animate-out', 'animate-none'])

const noDecorativeAnimation = {
  meta: { type: 'problem', docs: { description: 'No decorative animation. Loading indicators and open or close transitions only' } },
  create(context) {
    const report = (node) => context.report({ node, message: 'Decorative animation is not allowed. Use a loading indicator or an open or close transition.' })
    const isDecorative = (token) => token.startsWith('[animation:') || (token.startsWith('animate-') && !ALLOWED_ANIMATE.has(token))
    return {
      JSXOpeningElement(node) {
        const attr = node.attributes?.find((a) => a.type === 'JSXAttribute' && a.name?.name === 'className')
        const tokens = classText(attr?.value).split(/\s+/).filter(Boolean).map((t) => t.startsWith('[') ? t : t.slice(t.lastIndexOf(':') + 1))
        if (tokens.some(isDecorative)) report(node)
      },
      JSXAttribute(node) {
        if (node.name?.name !== 'style' || node.value?.type !== 'JSXExpressionContainer') return
        const expression = node.value.expression
        if (expression.type !== 'ObjectExpression') return
        for (const property of expression.properties) {
          if (property.type !== 'Property') continue
          const key = String(property.key.name ?? property.key.value ?? '')
          if (!/^animation/i.test(key)) continue
          if (classText(property.value).trim() === 'none') continue
          report(property)
        }
      },
    }
  },
}

export default {
  meta: { name: 'design-language' },
  rules: { 'no-raw-table': rawTag, 'no-base-control': baseControl, 'no-em-dash': noEmDash, 'no-comments': noComments, 'no-literal-colors': noLiteralColors, 'no-palette-classes': noPaletteClasses, 'no-decorative-effects': noDecorativeEffects, 'no-hand-format': noHandFormat, 'no-emoji': noEmoji, 'no-decorative-animation': noDecorativeAnimation },
}
