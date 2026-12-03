import { describe, it, expect } from 'vitest'
import { buildSubscriptionNameMap, getDownloadSource } from './DownloadSource.js'

describe('DownloadSource', () => {
    const names = buildSubscriptionNameMap([
        { Id: 'A1B2C3D4-0000-0000-0000-000000000001', Name: 'Life on Mars' },
        { Id: 'a1b2c3d4-0000-0000-0000-000000000002', Name: '' }
    ])

    it('getDownloadSource_ShouldReturnSubscriptionName_WhenIdIsKnown', () => {
        // Arrange
        const id = 'a1b2c3d4-0000-0000-0000-000000000001'
        // Act
        const source = getDownloadSource(id, names)
        // Assert
        expect(source).toEqual({ label: 'Abo: Life on Mars', kind: 'subscription' })
    })

    it('getDownloadSource_ShouldReturnManual_WhenIdIsNull', () => {
        // Arrange
        const id = null
        // Act
        const source = getDownloadSource(id, names)
        // Assert
        expect(source).toEqual({ label: 'Manuell', kind: 'manual' })
    })

    it('getDownloadSource_ShouldReturnManual_WhenIdIsEmptyGuid', () => {
        // Arrange
        const id = '00000000-0000-0000-0000-000000000000'
        // Act
        const source = getDownloadSource(id, names)
        // Assert
        expect(source.kind).toBe('manual')
    })

    it('getDownloadSource_ShouldReturnDeleted_WhenIdIsUnknown', () => {
        // Arrange
        const id = 'ffffffff-0000-0000-0000-000000000009'
        // Act
        const source = getDownloadSource(id, names)
        // Assert
        expect(source).toEqual({ label: 'Gelöschtes Abo', kind: 'deleted' })
    })

    it('buildSubscriptionNameMap_ShouldUsePlaceholder_WhenNameIsEmpty', () => {
        // Arrange
        const id = 'a1b2c3d4-0000-0000-0000-000000000002'
        // Act
        const source = getDownloadSource(id, names)
        // Assert
        expect(source.label).toBe('Abo: Unbenanntes Abo')
    })
})
