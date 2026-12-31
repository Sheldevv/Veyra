; Comments
(doc_comment) @comment.doc
[
  (line_comment)
  (hash_comment)
  (block_comment)
] @comment

; Literals
(integer_literal) @number
(float_literal) @number
[
  (string_literal)
  (multiline_string_literal)
  (char_literal)
] @string
(interpolated_string) @string.special
[
  (boolean_literal)
  (null_literal)
] @constant.builtin

; Declarations
(function_declaration
  (identifier) @function)
(method_declaration
  (identifier) @function.method)
(class_declaration
  (identifier) @type)
(struct_declaration
  (identifier) @type)
(enum_declaration
  (identifier) @type)
(enum_member
  (identifier) @constant)
(field_declaration
  (identifier) @property)
(variable_declaration
  (identifier) @variable)
(parameter
  (identifier) @variable.parameter)
(namespace_declaration
  (dotted_name) @type)
(import_directive
  (dotted_name) @type)
(using_directive
  (dotted_name) @type)

; Types
(primitive_type) @type.builtin
(named_type) @type
(function_type
  "->" @operator)
(set_type
  (type) @type)
(dict_type
  (type) @type)

; Keywords
[
  "fn"
  "function"
  "def"
  "class"
  "struct"
  "enum"
  "extends"
  "namespace"
  "import"
  "using"
  "as"
  "const"
  "public"
  "private"
  "internal"
  "static"
  "override"
  "if"
  "elif"
  "elseif"
  "else"
  "while"
  "loop"
  "for"
  "in"
  "of"
  "switch"
  "case"
  "default"
  "match"
  "try"
  "catch"
  "except"
  "finally"
  "throw"
  "return"
  "new"
] @keyword
[
  (break_statement)
  (continue_statement)
] @keyword
[
  (self_expression)
  (super_expression)
] @variable.special
[
  "true"
  "false"
  "True"
  "False"
  "null"
  "None"
] @boolean

; Calls, members and assignments
(call_expression
  function: (expression
    (primary_expression
      (identifier) @function.call)))
(call_expression
  function: (expression
    (primary_expression
      (member_expression
        property: (identifier) @function.method.call))))
(member_expression
  property: (identifier) @property)
(dictionary_entry
  (identifier) @property)
(assignment_expression
  left: (identifier) @variable)
(assignment_expression
  left: (member_expression
    property: (identifier) @property))

; Patterns and constructors
(wildcard_pattern) @variable.special
(name_pattern
  (dotted_name
    (identifier) @constant))
(constructor_pattern
  (dotted_name
    (identifier) @constructor))
(new_expression
  (type
    (named_type
      (dotted_name
        (identifier) @type))))

; Operators
[
  "="
  "+="
  "-="
  "*="
  "/="
  "%="
  "&="
  "|="
  "^="
  "<<="
  ">>="
  "=="
  "!="
  "<"
  "<="
  ">"
  ">="
  "&&"
  "||"
  "!"
  "&"
  "|"
  "^"
  "~"
  "??"
  "?"
  "+"
  "-"
  "*"
  "/"
  "%"
  "<<"
  ">>"
  "++"
  "--"
  "=>"
  "->"
  "and"
  "or"
  "not"
] @operator
"@" @operator

; Punctuation
[
  "("
  ")"
  "{"
  "}"
  "["
  "]"
] @punctuation.bracket
[
  ","
  ":"
  "."
] @punctuation.delimiter
