/**
 * Tree-sitter grammar for the Veyra programming language.
 *
 * The default Veyra profile uses C-style braces and `fn` declarations. This grammar
 * also accepts `function` and the keyword-oriented keywords used by the built-in Lua
 * profile so that all `.vey` files get useful highlighting and outline entries.
 */
module.exports = grammar({
  name: 'veyra',

  extras: $ => [
    /[ \t\r\n\f]+/,
    $.doc_comment,
    $.line_comment,
    $.hash_comment,
    $.block_comment,
    ';',
  ],

  word: $ => $.identifier,

  conflicts: $ => [
    [$.return_statement],
    [$.parameter, $.primary_expression],
  ],

  rules: {
    source_file: $ => repeat($._top_level_item),

    _top_level_item: $ => choice(
      $.import_directive,
      $.using_directive,
      $._declaration,
      $.statement,
    ),

    // ---------------------------------------------------------------------
    // Comments and literals
    // ---------------------------------------------------------------------

    line_comment: _ => token(seq('//', /[^\r\n]*/)),
    hash_comment: _ => token(seq('#', /[^\r\n]*/)),
    doc_comment: _ => token(prec(1, seq('///', /[^\r\n]*/))),
    block_comment: _ => token(seq('/*', /([^*]|\*+[^*/])*\*+\//)),

    identifier: _ => /[A-Za-z_][A-Za-z0-9_]*/,
    wildcard: _ => '_',

    integer_literal: _ => token(choice(
      /0[xX][0-9a-fA-F][0-9a-fA-F_]*/,
      /0[bB][01][01_]*/,
      /0[oO][0-7][0-7_]*/,
      /[0-9][0-9_]*/,
    )),

    float_literal: _ => token(choice(
      /[0-9][0-9_]*\.[0-9][0-9_]*([eE][+-]?[0-9][0-9_]*)?/,
      /[0-9][0-9_]*[eE][+-]?[0-9][0-9_]*/,
    )),

    string_literal: _ => token(/"([^"\\\r\n]|\\.)*"/),

    multiline_string_literal: $ => seq(
      '"""',
      repeat(choice(/[^"\\]/, /\\./, '"')),
      '"""',
    ),

    interpolated_string: _ => token(seq(
      '`',
      repeat(choice(/[^`\\]/, /\\./)),
      '`',
    )),

    char_literal: _ => token(/'([^'\\\r\n]|\\.)'/),

    boolean_literal: _ => choice('true', 'false', 'True', 'False'),
    null_literal: _ => choice('null', 'None'),

    // ---------------------------------------------------------------------
    // Imports and namespace directives
    // ---------------------------------------------------------------------

    import_directive: $ => seq(
      'import',
      choice(
        $.dotted_name,
        $.string_literal,
      ),
      optional(seq('@', $.identifier, $.argument_list)),
      optional(seq('as', $.identifier)),
    ),

    using_directive: $ => seq(
      'using',
      $.dotted_name,
      optional(seq('as', $.identifier)),
    ),

    dotted_name: $ => seq($.identifier, repeat(seq('.', $.identifier))),

    // ---------------------------------------------------------------------
    // Types
    // ---------------------------------------------------------------------

    type: $ => choice(
      $.primitive_type,
      $.named_type,
      $.array_type,
      $.set_type,
      $.dict_type,
      $.function_type,
    ),

    primitive_type: _ => choice(
      'int', 'uint', 'long', 'ulong', 'short', 'ushort',
      'byte', 'sbyte', 'float', 'double', 'bool', 'char',
      'string', 'void', 'dynamic',
    ),

    named_type: $ => $.dotted_name,

    // `T[]` is a dynamic list; `T[N]` is a fixed-size array.
    array_type: $ => prec(2, seq(
      choice($.primitive_type, $.named_type, $.set_type, $.dict_type),
      '[',
      optional($.expression),
      ']',
    )),

    set_type: $ => seq('set', '[', $.type, ']'),
    dict_type: $ => seq('dict', '[', $.type, ']'),

    function_type: $ => seq(
      '(',
      optional(seq($.type, repeat(seq(',', $.type)))),
      ')',
      '->',
      $.type,
    ),

    // ---------------------------------------------------------------------
    // Declarations
    // ---------------------------------------------------------------------

    modifiers: $ => repeat1(choice(
      'public',
      'private',
      'internal',
      'static',
      'override',
    )),

    _declaration: $ => choice(
      $.function_declaration,
      $.class_declaration,
      $.struct_declaration,
      $.enum_declaration,
      $.namespace_declaration,
    ),

    function_declaration: $ => seq(
      optional($.modifiers),
      choice('fn', 'function', 'def'),
      $.identifier,
      $.parameter_list,
      optional(seq('->', $.type)),
      choice(
        $.block,
        seq('=', $.expression),
        seq(':', $.block),
      ),
    ),

    parameter_list: $ => seq(
      '(',
      optional(seq($.parameter, repeat(seq(',', $.parameter)))),
      ')',
    ),

    parameter: $ => seq(
      $.identifier,
      optional(seq(':', $.type)),
      optional(seq('=', $.expression)),
    ),

    class_declaration: $ => seq(
      optional($.modifiers),
      'class',
      $.identifier,
      optional($.parameter_list),
      optional(seq('extends', $.dotted_name, optional($.argument_list))),
      $.class_body,
    ),

    class_body: $ => seq('{', repeat($._class_member), '}'),

    _class_member: $ => choice(
      $.method_declaration,
      $.field_declaration,
    ),

    method_declaration: $ => seq(
      optional($.modifiers),
      choice('fn', 'function', 'def'),
      $.identifier,
      $.parameter_list,
      optional(seq('->', $.type)),
      choice(
        $.block,
        seq('=', $.expression),
        seq(':', $.block),
      ),
    ),

    field_declaration: $ => seq(
      optional($.modifiers),
      optional('const'),
      $.identifier,
      choice(
        seq(':', $.type, optional(seq('=', $.expression))),
        seq('=', $.expression),
      ),
    ),

    struct_declaration: $ => seq(
      optional($.modifiers),
      'struct',
      $.identifier,
      $.struct_body,
    ),

    struct_body: $ => seq('{', repeat(choice($.method_declaration, $.field_declaration)), '}'),

    enum_declaration: $ => seq(
      optional($.modifiers),
      'enum',
      $.identifier,
      optional(seq(':', $.type)),
      $.enum_body,
    ),

    enum_body: $ => seq(
      '{',
      optional(seq($.enum_member, repeat(seq(',', $.enum_member)), optional(','))),
      '}',
    ),

    enum_member: $ => seq(
      $.identifier,
      optional(seq('=', $.expression)),
    ),

    namespace_declaration: $ => seq(
      optional($.modifiers),
      'namespace',
      $.dotted_name,
      '{',
      repeat(choice($._declaration, $.using_directive)),
      '}',
    ),

    // ---------------------------------------------------------------------
    // Statements
    // ---------------------------------------------------------------------

    block: $ => seq('{', repeat($.statement), '}'),

    statement: $ => choice(
      $.variable_declaration,
      $.return_statement,
      $.throw_statement,
      $.break_statement,
      $.continue_statement,
      $.if_statement,
      $.while_statement,
      $.loop_statement,
      $.for_in_statement,
      $.switch_statement,
      $.try_statement,
      $.expression_statement,
    ),

    variable_declaration: $ => seq(
      optional('const'),
      $.identifier,
      ':',
      $.type,
      optional(seq('=', $.expression)),
    ),

    expression_statement: $ => $.expression,

    return_statement: $ => seq('return', optional($.expression)),
    throw_statement: $ => seq('throw', $.expression),
    break_statement: _ => 'break',
    continue_statement: _ => 'continue',

    if_statement: $ => prec.right(1, seq(
      'if',
      $.expression,
      $.block,
      repeat(seq(choice('elseif', 'elif'), $.expression, $.block)),
      optional(seq('else', choice($.block, $.if_statement))),
    )),

    while_statement: $ => seq('while', $.expression, $.block),
    loop_statement: $ => seq('loop', $.block),

    for_in_statement: $ => seq(
      'for',
      optional('('),
      $.identifier,
      optional(seq(':', $.type)),
      choice('in', 'of'),
      $.expression,
      optional(')'),
      $.block,
    ),

    switch_statement: $ => seq(
      'switch',
      $.expression,
      '{',
      repeat(choice($.switch_case, $.switch_default)),
      '}',
    ),

    switch_case: $ => seq(
      'case',
      $.pattern,
      ':',
      repeat($.statement),
    ),

    switch_default: $ => seq('default', ':', repeat($.statement)),

    try_statement: $ => seq(
      'try',
      $.block,
      repeat($.catch_clause),
      optional(seq('finally', $.block)),
    ),

    catch_clause: $ => seq(
      choice('catch', 'except'),
      optional(choice(
        seq('(', $.type, optional($.identifier), ')'),
        seq($.type, optional($.identifier)),
      )),
      $.block,
    ),

    // ---------------------------------------------------------------------
    // Expressions
    // ---------------------------------------------------------------------

    expression: $ => choice(
      $.assignment_expression,
      $.ternary_expression,
      $.lambda_expression,
      $.null_coalescing_expression,
      $.logical_or_expression,
      $.logical_and_expression,
      $.bitwise_or_expression,
      $.bitwise_xor_expression,
      $.bitwise_and_expression,
      $.equality_expression,
      $.relational_expression,
      $.shift_expression,
      $.additive_expression,
      $.multiplicative_expression,
      $.unary_expression,
      $.postfix_expression,
      $.primary_expression,
    ),

    // `x = value`, `x += value`, etc. Assignment is right-associative.
    assignment_expression: $ => prec.right(1, seq(
      field('left', choice($.identifier, $.member_expression, $.index_expression)),
      field('operator', choice('=', '+=', '-=', '*=', '/=', '%=', '&=', '|=', '^=', '<<=', '>>=')),
      field('right', $.expression),
    )),

    ternary_expression: $ => prec.right(2, seq(
      $.expression,
      '?',
      $.expression,
      ':',
      $.expression,
    )),

    null_coalescing_expression: $ => prec.left(3, seq(
      $.expression, '??', $.expression,
    )),

    logical_or_expression: $ => prec.left(4, seq(
      $.expression, choice('||', 'or'), $.expression,
    )),

    logical_and_expression: $ => prec.left(5, seq(
      $.expression, choice('&&', 'and'), $.expression,
    )),

    bitwise_or_expression: $ => prec.left(6, seq(
      $.expression, '|', $.expression,
    )),

    bitwise_xor_expression: $ => prec.left(7, seq(
      $.expression, '^', $.expression,
    )),

    bitwise_and_expression: $ => prec.left(8, seq(
      $.expression, '&', $.expression,
    )),

    equality_expression: $ => prec.left(9, seq(
      $.expression,
      choice('==', '!='),
      $.expression,
    )),

    relational_expression: $ => prec.left(10, seq(
      $.expression,
      choice('<', '<=', '>', '>='),
      $.expression,
    )),

    shift_expression: $ => prec.left(11, seq(
      $.expression, choice('<<', '>>'), $.expression,
    )),

    additive_expression: $ => prec.left(12, seq(
      $.expression, choice('+', '-'), $.expression,
    )),

    multiplicative_expression: $ => prec.left(13, seq(
      $.expression, choice('*', '/', '%'), $.expression,
    )),

    unary_expression: $ => prec(14, seq(
      choice('!', '-', '+', '~', '++', '--', 'not'),
      $.expression,
    )),

    postfix_expression: $ => prec(15, seq(
      $.primary_expression,
      choice('++', '--'),
    )),

    primary_expression: $ => choice(
      $.identifier,
      $.self_expression,
      $.super_expression,
      $.literal,
      $.interpolated_string,
      $.parenthesized_expression,
      $.list_literal,
      $.collection_literal,
      $.new_expression,
      $.match_expression,
      $.call_expression,
      $.member_expression,
      $.index_expression,
    ),

    literal: $ => choice(
      $.integer_literal,
      $.float_literal,
      $.string_literal,
      $.multiline_string_literal,
      $.char_literal,
      $.boolean_literal,
      $.null_literal,
    ),

    self_expression: _ => 'self',
    super_expression: _ => 'super',

    parenthesized_expression: $ => seq('(', $.expression, ')'),

    list_literal: $ => seq(
      '[',
      optional(seq($.expression, repeat(seq(',', $.expression)), optional(','))),
      ']',
    ),

    collection_literal: $ => seq(
      '{',
      optional(seq($._collection_entry, repeat(seq(',', $._collection_entry)), optional(','))),
      '}',
    ),

    _collection_entry: $ => choice($.dictionary_entry, $.expression),

    dictionary_entry: $ => seq(
      choice($.identifier, $.string_literal),
      ':',
      $.expression,
    ),

    call_expression: $ => prec(16, seq(
      field('function', $.expression),
      field('arguments', $.argument_list),
    )),

    argument_list: $ => seq(
      '(',
      optional(seq($.expression, repeat(seq(',', $.expression)), optional(','))),
      ')',
    ),

    member_expression: $ => prec(16, seq(
      field('object', $.expression),
      '.',
      field('property', $.identifier),
    )),

    index_expression: $ => prec(16, seq(
      field('object', $.expression),
      '[',
      field('index', $.expression),
      ']',
    )),

    new_expression: $ => seq(
      'new',
      $.type,
      $.argument_list,
    ),

    // Expression-bodied and block-bodied lambdas; a block body is parsed as a
    // collection literal when it contains only expressions, which keeps highlighting useful.
    lambda_expression: $ => choice(
      seq($.lambda_parameters, '=>', $.expression),
      prec(1, seq($.identifier, '=>', $.expression)),
    ),

    lambda_parameters: $ => seq(
      '(',
      optional(seq($.parameter, repeat(seq(',', $.parameter)))),
      ')',
    ),

    match_expression: $ => seq(
      'match',
      $.expression,
      '{',
      optional(seq($.match_arm, repeat(seq(optional(','), $.match_arm)), optional(','))),
      '}',
    ),

    match_arm: $ => seq(
      $.pattern,
      '=>',
      $.expression,
    ),

    pattern: $ => choice(
      $.wildcard_pattern,
      $.literal_pattern,
      $.name_pattern,
      $.constructor_pattern,
    ),

    wildcard_pattern: _ => '_',
    literal_pattern: $ => choice(
      $.integer_literal,
      $.float_literal,
      $.string_literal,
      $.multiline_string_literal,
      $.char_literal,
      $.boolean_literal,
      $.null_literal,
    ),
    name_pattern: $ => $.dotted_name,
    constructor_pattern: $ => seq($.dotted_name, $.argument_list),
  },
});
