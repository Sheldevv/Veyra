; Indent the interior of braces, brackets and parentheses.
(block
  "{" @start
  "}" @end) @indent
(class_body
  "{" @start
  "}" @end) @indent
(struct_body
  "{" @start
  "}" @end) @indent
(enum_body
  "{" @start
  "}" @end) @indent
(switch_statement
  "{" @start
  "}" @end) @indent
(collection_literal
  "{" @start
  "}" @end) @indent
(argument_list
  "(" @start
  ")" @end) @indent
(parameter_list
  "(" @start
  ")" @end) @indent
(lambda_parameters
  "(" @start
  ")" @end) @indent
(list_literal
  "[" @start
  "]" @end) @indent
(index_expression
  "[" @start
  "]" @end) @indent
(array_type
  "[" @start
  "]" @end) @indent

; Indent the statements after a case/default colon.
(switch_case
  ":" @start) @indent
(switch_default
  ":" @start) @indent
