package transform

import (
	"fmt"
	"strconv"
	"strings"
)

// UnitNormalizationError is raised when a unit-normalization expression is unsafe
// or cannot be evaluated.
type UnitNormalizationError struct {
	Message string
}

func (e *UnitNormalizationError) Error() string { return e.Message }

const allowedUnitChars = "x0123456789.+-*/() "

// Normalize applies a safe arithmetic unit-normalization expression over the
// symbol x (the raw value). An empty expression is the identity.
func Normalize(rawValue float64, unitNormalization string) (float64, error) {
	if unitNormalization == "" {
		return rawValue, nil
	}

	for _, ch := range unitNormalization {
		if !strings.ContainsRune(allowedUnitChars, ch) {
			return 0, &UnitNormalizationError{
				Message: fmt.Sprintf("Unsafe unit_normalization expression: '%s'", unitNormalization),
			}
		}
	}

	value, err := evaluateExpression(unitNormalization, rawValue)
	if err != nil {
		return 0, &UnitNormalizationError{
			Message: fmt.Sprintf("Failed to apply unit_normalization '%s' to value %v: %s", unitNormalization, rawValue, err),
		}
	}
	return value, nil
}

type expressionEvaluator struct {
	text     string
	x        float64
	position int
}

func evaluateExpression(expression string, x float64) (float64, error) {
	e := &expressionEvaluator{text: expression, x: x}
	value, err := e.parseExpression()
	if err != nil {
		return 0, err
	}
	e.skipWhitespace()
	if e.position != len(e.text) {
		return 0, fmt.Errorf("unexpected token at position %d", e.position)
	}
	return value, nil
}

func (e *expressionEvaluator) parseExpression() (float64, error) {
	value, err := e.parseTerm()
	if err != nil {
		return 0, err
	}
	for {
		e.skipWhitespace()
		switch {
		case e.match('+'):
			rhs, err := e.parseTerm()
			if err != nil {
				return 0, err
			}
			value += rhs
		case e.match('-'):
			rhs, err := e.parseTerm()
			if err != nil {
				return 0, err
			}
			value -= rhs
		default:
			return value, nil
		}
	}
}

func (e *expressionEvaluator) parseTerm() (float64, error) {
	value, err := e.parseFactor()
	if err != nil {
		return 0, err
	}
	for {
		e.skipWhitespace()
		switch {
		case e.match('*'):
			rhs, err := e.parseFactor()
			if err != nil {
				return 0, err
			}
			value *= rhs
		case e.match('/'):
			rhs, err := e.parseFactor()
			if err != nil {
				return 0, err
			}
			if rhs == 0 {
				return 0, fmt.Errorf("division by zero")
			}
			value /= rhs
		default:
			return value, nil
		}
	}
}

func (e *expressionEvaluator) parseFactor() (float64, error) {
	e.skipWhitespace()
	if e.match('-') {
		v, err := e.parseFactor()
		return -v, err
	}
	if e.match('+') {
		return e.parseFactor()
	}
	if e.match('(') {
		value, err := e.parseExpression()
		if err != nil {
			return 0, err
		}
		e.skipWhitespace()
		if !e.match(')') {
			return 0, fmt.Errorf("missing closing parenthesis")
		}
		return value, nil
	}
	if e.position < len(e.text) && e.text[e.position] == 'x' {
		e.position++
		return e.x, nil
	}
	return e.parseNumber()
}

func (e *expressionEvaluator) parseNumber() (float64, error) {
	start := e.position
	for e.position < len(e.text) {
		c := e.text[e.position]
		if (c >= '0' && c <= '9') || c == '.' {
			e.position++
			continue
		}
		break
	}
	if start == e.position {
		return 0, fmt.Errorf("expected number at position %d", e.position)
	}
	value, err := strconv.ParseFloat(e.text[start:e.position], 64)
	if err != nil {
		return 0, err
	}
	return value, nil
}

func (e *expressionEvaluator) skipWhitespace() {
	for e.position < len(e.text) && e.text[e.position] == ' ' {
		e.position++
	}
}

func (e *expressionEvaluator) match(expected byte) bool {
	if e.position < len(e.text) && e.text[e.position] == expected {
		e.position++
		return true
	}
	return false
}
