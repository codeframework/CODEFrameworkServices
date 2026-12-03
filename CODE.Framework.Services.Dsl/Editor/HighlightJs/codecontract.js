// Language definition for highlight.js 11.
function codeContract(hljs) {
  const identifier = /@?[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}\p{Cf}]*/;
  const qualifiedName = `${identifier.source}(?:\\.${identifier.source})*`;
  const attributeName = `${identifier.source}(?:(?:::|\\.)${identifier.source})*`;
  const space = /[ \t]+/;
  const operationEnd = /(?=[ \t]*[(;])/;
  const restVerbs = [
    "post", "get", "put", "delete", "head", "trace", "search", "connect", "propfind",
    "proppatch", "patch", "mkcol", "copy", "move", "lock", "unlock", "options", "postorput",
  ].join("|").replace(/[a-z]/g, letter => "[" + letter + letter.toUpperCase() + "]");
  const comments = [hljs.COMMENT(/--|\/\/|\\\\/, /$/), hljs.C_BLOCK_COMMENT_MODE];
  const markdown = [
    { scope: "code", match: /(`+)[^`\r\n]+\1/ },
    { scope: "strong", match: /(?:\*\*[^*\r\n]+\*\*|__[^_\r\n]+__)/ },
    { scope: "emphasis", match: /(?:\*[^*\r\n]+\*|_[^_\r\n]+_)/ },
    { scope: "link", match: /\[[^\]\r\n]+\]\([^\r\n)]+\)|https?:\/\/[^\s<>()]+/ },
  ];
  const documentationKey = /(?:summary|description|externalDocumentation|url)[ \t]*:/y;
  const attributeValues = [
    ...comments,
    hljs.END_SAME_AS_BEGIN({ scope: "string", begin: /("{3,})/, end: /("{3,})/ }),
    { scope: "string", begin: /@"/, end: /"/, contains: [{ match: /""/ }] },
    hljs.QUOTE_STRING_MODE,
    hljs.APOS_STRING_MODE,
    { scope: "attr", match: hljs.regex.concat(identifier, /(?=[ \t]*=(?!=))/) },
    { match: [/\bRestMethods/, /\./, identifier], scope: { 1: "type", 3: "literal" } },
    { scope: "literal", match: /\b(?:true|false|null|default)\b/ },
    hljs.C_NUMBER_MODE,
  ];
  attributeValues.push(
    { begin: /\(/, end: /\)/, contains: attributeValues },
    { begin: /\[/, end: /\]/, contains: attributeValues },
    { begin: /\{/, end: /\}/, contains: attributeValues },
  );

  const documentation = [
    {
      scope: "string",
      begin: [/^[ \t]*/, /summary|description|url/, /[ \t]*:[ \t]*/, /\|?/, /[ \t]*$/],
      beginScope: { 2: "attr", 4: "operator" },
      end: /^[ \t]*(?=\S)/,
      returnEnd: true,
      "on:begin": (match, response) => {
        response.data.indent = match[1].length;
        response.data.literal = match[4] === "|";
      },
      "on:end": (match, response) => {
        const indent = match[0].length;
        if (indent <= response.data.indent) return;
        // In an implicit block, a recognized key starts the next field even at a deeper indent.
        documentationKey.lastIndex = match.index + indent;
        if (response.data.literal || !documentationKey.test(match.input)) response.ignoreMatch();
      },
      contains: markdown,
    },
    {
      scope: "string",
      begin: [/^[ \t]*/, /summary|description|externalDocumentation|url/, /[ \t]*:/],
      beginScope: { 2: "attr" },
      end: /$/,
      contains: markdown,
    },
  ];
  const attributes = {
    scope: "meta",
    begin: /\[/,
    end: /\]/,
    contains: [
      { scope: "title", match: hljs.regex.concat(attributeName, /(?=[ \t]*[(,\]])/) },
      ...attributeValues,
    ],
  };
  const propertyType = hljs.regex.concat(attributeName, /(?:<[^;={}\r\n]+>)?(?:\?|\[[,]*\])*/);
  const dateTimeType = /(?:datetime|(?:(?:global::)?System\.)?DateTime)(?:[ \t]*\?)?/;
  const dateTimeDefault = /(?:(?:[uU][tT][cC])?[nN][oO][wW]|[tT][oO][dD][aA][yY])/;
  const declarationEnd = /(?![ \t\r\n]*[=;(])(?=[ \t\r\n:{]|--|\/\/|\/\*|\\\\|$)/;
  const nextDeclaration = hljs.regex.concat(/\b(?:data|contract|enum)\b/, space, identifier, declarationEnd);
  const requiredness = /\b(?:(?:optional|required)\b|v[0-9]+\.[0-9]+\.[0-9]+(?=\s))/;
  const dataMembers = (inline = false) => {
    const suffix = inline ? /(?=\s*[=;,}])/ : /(?=[ \t]*[=;])/;
    const initializerEnd = inline ? /(?=\s*[,;}])/ : /(?=[ \t]*;)/;
    const dateTimeEnd = inline ? /(?=(?:[ \t]*\))*\s*[,;}])/ : /(?=(?:[ \t]*\))*[ \t]*;)/;
    const propertyName = hljs.regex.concat(identifier, suffix);
    return [
      ...documentation,
      ...comments,
      attributes,
      { match: [/:[ \t]*/, propertyType], scope: { 2: "type" } },
      { match: [requiredness, space, propertyName], scope: { 1: "keyword", 3: "property" } },
      { match: [/\binline\b/, /[ \t]*\([ \t]*/, /\d[\w]*/, /[ \t]*\)/], scope: { 1: "keyword", 3: "number" } },
      { scope: "keyword", match: inline ? /\b(?:named|inline)\b(?=[ \t]+(?![ \t]*[=;,}]))/ : /\b(?:named|inline)\b(?=[ \t]+(?![ \t]*[=;]))/ },
      {
        match: [dateTimeType, space, identifier, /[ \t]*=[ \t]*(?:\([ \t]*)*/, hljs.regex.concat(dateTimeDefault, dateTimeEnd)],
        scope: { 1: "type", 3: "property", 5: "literal" },
      },
      { match: [propertyType, space, propertyName], scope: { 1: "type", 3: "property" } },
      { scope: "property", match: propertyName },
      { scope: "keyword", match: requiredness },
      { match: [/=[ \t]*/, /[mM](?:[iI][nN]|[aA][xX])(?:[vV][aA][lL][uU][eE])?/, initializerEnd], scope: { 2: "literal" } },
      {
        begin: /=/, end: inline ? /(?=[,;}])/ : /;/,
        contains: [
          { scope: "literal", match: /''/ },
          ...attributeValues,
          { scope: "variable.constant", match: hljs.regex.concat(identifier, initializerEnd) },
        ],
      },
    ];
  };
  const data = {
    begin: [/\bdata\b/, space, identifier, declarationEnd],
    beginScope: { 1: "keyword", 3: "title.class" },
    end: `\\}|(?=${nextDeclaration})`,
    contains: dataMembers(),
  };
  const inlineData = { begin: /\{/, end: /\}/, contains: dataMembers(true) };
  const inlineDataName = { scope: "title.class", match: hljs.regex.concat(identifier, /(?=\s*[:{])/) };
  const inlineBaseType = { match: [/:[ \t]*/, propertyType], scope: { 2: "type" } };
  const parameters = {
    begin: /\(/, end: /\)/,
    contains: [
      ...documentation,
      ...comments,
      attributes,
      inlineBaseType,
      inlineDataName,
      inlineData,
      { scope: "type", match: qualifiedName },
    ],
  };
  const enumDeclaration = {
    begin: [/\benum\b/, space, identifier, declarationEnd],
    beginScope: { 1: "keyword", 3: "title.class" },
    end: /\}/,
    contains: [
      ...documentation,
      ...comments,
      attributes,
      { match: [/:[ \t]*/, attributeName], scope: { 2: "type" } },
      { scope: "variable.constant", match: hljs.regex.concat(identifier, /(?=[ \t]*(?:[=,}]|$))/) },
      { begin: /=/, end: /(?=[,}])/, contains: attributeValues },
    ],
  };

  return {
    name: "CODE Framework Contract",
    unicodeRegex: true,
    disableAutodetect: true,
    contains: [
      ...documentation,
      ...comments,
      attributes,
      {
        begin: /\busing\b/, beginScope: "keyword", end: /;/,
        contains: [
          ...comments,
          { scope: "keyword", match: /\b(?:static|unsafe)\b/ },
          { scope: "attr", match: hljs.regex.concat(identifier, /(?=[ \t]*=)/) },
          { scope: "title", match: attributeName },
        ],
      },
      { match: [/\bnamespace\b/, space, qualifiedName], scope: { 1: "keyword", 3: "title" } },
      {
        begin: [/\bcontract\b/, space, identifier, declarationEnd],
        beginScope: { 1: "keyword", 3: "title.class" },
        end: "\\{(?![^{}]*\\}\\s*(?::|" + identifier.source + "\\s*[;(]))|(?=\\S)",
        contains: comments,
        relevance: 5,
      },
      data,
      enumDeclaration,
      { scope: "keyword", match: /\b(?:async|sync)\b|>/ },
      { scope: "keyword", match: "\\b(?:" + restVerbs + ")\\b(?=[ \\t]*[>{:]|[ \\t]+@?[\\p{L}_])" },
      inlineBaseType,
      inlineDataName,
      inlineData,
      { match: [qualifiedName, space, hljs.regex.concat(identifier, operationEnd)], scope: { 1: "type", 3: "title.function" } },
      { scope: "title.function", match: hljs.regex.concat(identifier, operationEnd) },
      parameters,
    ],
  };
}

if (typeof module === "object" && module.exports) {
  module.exports = codeContract;
} else if (globalThis.hljs) {
  globalThis.hljs.registerLanguage("codecontract", codeContract);
}
